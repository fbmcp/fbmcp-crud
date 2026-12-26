# Real-Estate Channex Channel Integration

`real-estate/src/Fbmcp.Crud.RealEstate.Api/Channels/` implements optional two-way synchronization between `Fbmcp.Crud.RealEstate.Api` and the Channex channel manager (for Airbnb, Booking.com, and other OTAs).

## Configuration

| Key | Default | Notes |
| --- | --- | --- |
| `Channex:BaseUrl` | `https://staging.channex.io/api/v1/` | Must be an `https://` URL (validated in `ChannexOptions.Read`). |
| `Channex:ApiKey` | `""` | Sent in `user-api-key` header. When empty, channel sync is disabled and `ChannelWorker` is not registered. |
| `Channex:WebhookSecret` | `""` | Optional. When set, must be at least 32 characters (`MinSecretLength = 32`). Enables `POST /api/v1/channel-events`. |

`ChannexClient` uses a 30-second HTTP timeout and disables redirects (`AllowAutoRedirect = false`) so the API key is never sent to another host.

## Data Model (`RealEstateDbContext`)

- `channel_links`: One row per connected house (`HouseId` PK, unique `PropertyId`). Stores `State` (`open`, `closed`), Channex IDs (`PropertyId`, `RoomTypeId`, `RatePlanId`), `DetailsChanged`, `LiveAt`, `NightsHeld`, `Grouped`, `FullOn`, `LastSentAt`, `LastReceivedAt`, `LastCheckedAt`, `SendError`, `ReceiveError`, `Attempts`, `RetryAt`.
- `channel_changes`: Outbound dirty-range queue (`Id`, `HouseId`, `Kind` [`nights` or `prices`], `From`, `To`, `Attempts`, `RetryAt`, check constraint `"to" > "from"`). Stores date ranges rather than values; current state is computed from the database when sending.
- `channel_owners`: Maps `OwnerId` to a Channex `GroupId` so each owner only sees their own houses in Channex's account-linking UI.
- `channel_accounts`: Linked OTA accounts per house `(HouseId, ExternalId)` tracking `Platform`, `Active`, `WrongAmount` (true for Airbnb accounts not set to `"Payout Amount"`), `ImportedAt`, `Error`.
- `channel_requests`: Pending Airbnb guest requests (`Id`, `HouseId`, `Kind` [`booking`, `change`, `inquiry`], `GuestName`, `CheckIn`, `CheckOut`, `Guests`, `Amount`, `Currency`, `BookingId`, `MadeAt`).

## Endpoints

### Authenticated (`/api/v1/houses/{houseId:guid}/channel`)
- `GET /channel` (`getChannel`) — Returns `ChannelStatusDto` (`available`, `state`, `ready`, `live`, `waiting`, timestamps, error, `missing` house details, `accounts`, `requests`).
- `POST /channel` (`openChannel`) — Validates required house fields (`!Archived`, `RentalMode == ShortLet`, `NightlyRate > 0`, `MaxGuests`, `TimeZone`, `ContactEmail`, `ContactPhone <= 32`, `Address` 1–255 chars, `City`, valid ISO `Country` or English name). Opens the link and queues full `prices` and `nights` ranges.
- `DELETE /channel` (`closeChannel`) — Sets `State = Closed`, clears `LiveAt`, and queues full `nights` closure (if `RatePlanId` exists) while keeping Channex IDs so existing bookings continue arriving.
- `POST /channel/link` (`linkChannelAccount`) — Ensures an owner-scoped Channex group exists (using `pg_advisory_xact_lock(hashtextextended(owner, 0))` and a hashed group title `"Owner <sha256[..12]>"`), joins ungrouped properties, requests a Channex one-time token, and returns a single-use headless link URL (`/auth/exchange?...&channels=ABB,BDC`). If no account has imported bookings yet, sets `NightsHeld = true` and queues a full availability closure so nights stay closed until existing OTA bookings are imported.
- `POST /channel/check` (`checkChannel`) — Triggers `ChannelSignal.Wake()` so the background worker polls Channex on the next 2-second tick.
- `POST /channel/requests/{requestId}/answer` (`answerChannelRequest`) — Resolves a pending Airbnb request (`booking`, `change`, or `inquiry`) via Channex `live_feed/{id}/resolve`. Inquiries can only be accepted (preapproved with `block_instant_booking: true`); booking/change acceptances are rejected with `409` if nights clash locally.

### Webhook (`/api/v1/channel-events`)
- Mapped only when both `Channex:ApiKey` and `Channex:WebhookSecret` are set (`AllowAnonymous`, rate-limited under `portal-user`, excluded from OpenAPI).
- Verifies `X-Channex-Webhook-Secret` using SHA-256 + `CryptographicOperations.FixedTimeEquals`. Does not parse the body; calls `ChannelSignal.Wake()` and returns `204 No Content`.

## Sync Cycle (`ChannelWorker` and `ChannelSync`)

1. **Scheduling**: `ChannelWorker` ticks every `2 seconds`. It runs a round when woken by a signal, when `1 minute` has elapsed since the last poll, or when `ChannelSync.HasWorkAsync` detects pending link/change work.
2. **Single-runner lock**: `ChannelSync.RunAsync` opens a database connection and acquires PostgreSQL advisory lock `0x4348_414E_4E45_58` (`pg_try_advisory_lock`) for the duration of the round.
3. **Receive first (`ChannelReceiver.DrainAsync`)**:
   - Reads unacknowledged `booking_revisions/feed` pages (100 per page, oldest first).
   - Saves each revision inside `LockCalendar`, matching existing bookings by `ExternalId` or by an unlinked manual booking with matching `(HouseId, Channel, CheckIn, CheckOut)`. Always saves platform bookings even if dates overlap locally (marking them double-booked in calendar/list views).
   - Computes `(Gross, Fees)` in `PlatformBooking.Money`: Airbnb `amount` is payout (`gross = amount + commission`), while other OTAs provide guest price (`gross = amount`, `fees = min(commission, amount)`).
   - Acknowledges each revision (`booking_revisions/{id}/ack`) only after it is committed. If a revision fails to parse or save, that house is marked `held` so no nights can open until it is resolved.
   - If reading the feed fails, `ChannelPause` backs off exponentially (15s to 5m, or Channex's `Retry-After`) and nothing is sent.
4. **Accounts and requests (on poll/wakeup)**:
   - `ChannelAccounts.ReadAsync` syncs `channels`, triggers `load_future_reservations` once for active accounts with valid amount settings, and clears `NightsHeld` 3 minutes (`ImportTime`) after import was requested.
   - `ChannelRequests.ReadAsync` fetches unresolved `reservation_request`, `alteration_request`, and `inquiry` items from `live_feed` for active Airbnb accounts (filtering requests/inquiries older than 24 hours).
5. **Daily full queue**: Once per house-local day (cutoff at 02:00 in the house's timezone via `ChannelHouse.Today`), queues all 500 days (`ChannelHouse.Days = 500`) of `nights` and `prices`.
6. **Send (`ChannelSender.SendAsync`)**:
   - Lazily creates Channex `property` (with `allow_availability_autoupdate_on_modification = false`, `allow_availability_autoupdate_on_cancellation = false`, `state_length = 500`), `room_type`, and `rate_plan` (saving each ID immediately), or updates property details if `DetailsChanged`.
   - Before a house is `LiveAt`, sends `restrictions` (prices/min-stay, `stop_sell = true` when price <= 0) before `availability`. Once live, sends `availability` first so taken nights close immediately.
   - Merges consecutive days with identical values into date ranges (`date_from`, `date_to`).
   - Enforces a local per-house/per-kind throttle (`ChannelThrottle`: 10 calls/minute) and exponential retry backoff (30s to 1h, honoring `Retry-After`).
   - If any availability was sent, runs one more `ChannelReceiver.DrainAsync` pass to catch bookings created during the push.
