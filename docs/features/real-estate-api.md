# Real-Estate API

`real-estate/` (`Fbmcp.Crud.RealEstate.Api` and `Fbmcp.Crud.RealEstate.Data`) manages per-owner property portfolios, short-let bookings, long-let tenancies, nightly pricing overrides, maintenance tasks, financial ledgers, multi-house calendars, and portfolio/ROI summaries.

Every resource is scoped to `House.OwnerId` (the signed-in user's Keycloak subject from `ClaimsPrincipal.OwnerId()`). Accessing a house owned by another user returns `404 Not Found`. All endpoints require `AuthPolicies.Viewer`.

## Data Model (`RealEstateDbContext`)

Tables (snake_case, `decimal` stored as `numeric(14,2)`, enums stored as strings up to 32 chars):

- `houses`: Owner's properties (`Id`, `OwnerId`, `Name`, `Address`, `Postcode`, `PlaceId`, `Currency` [3-letter ISO], `Neighbourhood`, `City`, `Country`, `Type`, `Tenure`, `Bedrooms`, `Bathrooms`, `SquareFeet`, `SizeUnit`, `YearBuilt`, `PurchasePrice`, `PurchaseDate`, `CurrentValue`, `RentalMode`, `NightlyRate`, `MinNights`, `MaxGuests`, `TimeZone`, `ContactEmail`, `ContactPhone`, `Latitude`, `Longitude`, `Notes`, `Archived`, timestamps). Deleting a house cascades to bookings, tenancies, night prices, maintenance tasks, ledger entries, and channel tables.
- `bookings`: Short-let stays (`CheckOut > CheckIn` DB check constraint, unique index on `ExternalId`). Tracks `GuestName`, `CheckIn`, `CheckOut`, `Guests`, `Channel`, `GrossAmount`, `Fees`, `Status` (`tentative`, `confirmed`, `cancelled`), `Notes`, and platform fields (`ExternalId`, `RevisionId`, `RevisionAt`, `Source`, `ReservationCode`, `Currency`, `PlatformNotes`, `GuestEmail`, `GuestPhone`).
- `tenancies`: Long-let agreements (`EndsOn > StartsOn` DB check constraint when `EndsOn` is not null). Tracks `TenantName`, `StartsOn`, `EndsOn`, `MonthlyRent`, `Deposit`, `RentDay` (1–31), `Notes`.
- `night_prices`: Per-night overrides keyed by `(HouseId, Night)` storing optional `Price` and `MinNights`.
- `maintenance_tasks`: Tasks with `Title`, `Category`, `Priority`, `DueDate`, `Status`, `Vendor`, `EstimatedCost`, `ActualCost`, `CompletedOn`, `Recurrence` (`none`, `monthly`, `quarterly`, `yearly`), `Notes`, `ReviewTopic` (what guests complained about, when the task is for that; an update without it leaves it on).
- `ledger_entries`: Positive money entries (`amount >= 0` DB check constraint) with `Date`, `Kind` (`income`, `expense`), `Category` (`rent`, `mortgage`, `tax`, `insurance`, `utilities`, `maintenance`, `management`, `furnishing`, `other`), `Amount`, `Description`, `MaintenanceTaskId`, `TenancyId`, `RentMonth`. Unique index on `(TenancyId, RentMonth)`. Deleting a tenancy sets `TenancyId` to `NULL` so paid rent history stays in the ledger.

## Endpoints (`/api/v1`)

### Houses (`/api/v1/houses`)
- `GET /houses?archived={bool}` (`listHouses`) — Lists owner's houses ordered by `Name`, `CreatedAt`.
- `POST /houses` (`createHouse`) — Creates a house (`MaxPerOwner = 500`, returns `409` if limit reached). Validates 3-letter uppercase ASCII `currency`, IANA `timeZone`, paired `latitude`/`longitude`, and numeric ranges.
- `GET /houses/{id:guid}` (`getHouse`) — Returns one house with computed `postcodeDistrict`.
- `PUT /houses/{id:guid}` (`updateHouse`) — Replaces a house inside `LockCalendar`. If the house has an open Channex link, validates required channel fields, rejects currency changes, marks `DetailsChanged = true`, and queues price updates when `NightlyRate` or `MinNights` changes.
- `DELETE /houses/{id:guid}` (`deleteHouse`) — Deletes a house inside `LockCalendar`. Returns `409 Conflict` if the house has an open channel link or pending `ChannelChanges`.

### Bookings (`/api/v1/houses/{houseId:guid}/bookings`)
- `GET /bookings?from={date}&to={date}&page={n}&pageSize={n}` (`listBookings`) — Lists bookings (`CheckOut > from`, `CheckIn < to`), the latest first, annotated with `doubleBooked`. Returns a page: `items` and `total`, with `page` (from 1) and `pageSize` (default `100`, at most `500`).
- `POST /bookings` (`createBooking`) — Creates a booking (max `366` nights, `fees <= grossAmount`). Acquires `LockCalendar` (`SELECT 1 FROM houses WHERE id = ... FOR NO KEY UPDATE`) and returns `409` if non-cancelled nights overlap another non-cancelled booking or tenancy. Queues channel availability updates.
- `PUT /bookings/{id:guid}` (`updateBooking`) — Replaces a manual booking (with overlap check when extending/uncancelling). For platform bookings (`ExternalId != null`), only `Notes` is updated.
- `DELETE /bookings/{id:guid}` (`deleteBooking`) — Deletes a manual booking and queues channel availability updates. Returns `409` for platform bookings.
- `GET /bookings/{id:guid}/contact` (`getBookingContact`) — Returns guest `email`, `phone`, and `message` (`PlatformNotes`) separately from list endpoints.

### Tenancies (`/api/v1/houses/{houseId:guid}/tenancies`)
- `GET /tenancies` (`listTenancies`) — Lists tenancies newest first with computed monthly `rents` schedule (from the later of `StartsOn` or `CreatedAt` month up to the first unpaid upcoming rent).
- `POST /tenancies` (`createTenancy`) — Creates a tenancy inside `LockCalendar`, checking for overlaps against bookings and tenancies, and queues channel availability updates.
- `PUT /tenancies/{id:guid}` (`updateTenancy`) — Replaces a tenancy inside `LockCalendar` with overlap checks when expanding dates.
- `DELETE /tenancies/{id:guid}` (`deleteTenancy`) — Deletes a tenancy and queues channel availability updates; paid rent entries remain in `ledger_entries`.
- `POST /tenancies/{id:guid}/rents` (`payRent`) — Marks a due rent month as paid by inserting an `income` / `rent` `LedgerEntry` linked to `TenancyId` and `RentMonth`. Returns `409` if already paid.

### Nightly Prices (`/api/v1/houses/{houseId:guid}/prices`)
- `GET /prices?from={date}&to={date}` (`listPrices`) — Returns every night in the inclusive range (max `731` nights) resolved from `night_prices` or house defaults (`NightlyRate`, `MinNights ?? 1`), with `own` flag.
- `PUT /prices` (`setPrices`) — Updates `Price` and/or `MinNights` for `all`, `weekend` (Friday and Saturday), or `weekdays` in an inclusive range (max `731` nights), with optional `reset: true` to clear overrides first. Queues channel price updates.

### Maintenance (`/api/v1/houses/{houseId:guid}/maintenance`)
- `GET /maintenance?open={bool}&page={n}&pageSize={n}` (`listMaintenance`) — Lists tasks with a computed `overdue` flag: open ones first by due day, then the others, latest first. Returns a page: `items` and `total`, with `page` (from 1) and `pageSize` (default `100`, at most `500`).
- `POST /maintenance` (`createMaintenance`) and `PUT /maintenance/{id:guid}` (`updateMaintenance`) — Saves a task and returns `MaintenanceSaved(Task, Next)`:
  - When `Status == Done` and `ActualCost > 0`, creates or updates a linked `expense` / `maintenance` `LedgerEntry` (`MaintenanceTaskId = task.Id`). Clearing `Done` or setting `ActualCost <= 0` removes the linked ledger entry.
  - When transitioning from not-done to `Done` with `Recurrence != None`, creates the next `Planned` task stepping by 1 month, 3 months, or 1 year until strictly after `CompletedOn`.
- `DELETE /maintenance/{id:guid}` (`deleteMaintenance`) — Deletes the task and any linked ledger entry.

### Ledger (`/api/v1/houses/{houseId:guid}/ledger`)
- `GET /ledger?from={date}&to={date}&page={n}&pageSize={n}` (`listLedger`) — Lists entries (`Date >= from`, `Date < to`), newest first. Returns a page: `items` and `total`, with `page` (from 1) and `pageSize` (default `100`, at most `500`).
- `POST /ledger` (`createLedgerEntry`), `PUT /ledger/{id:guid}` (`updateLedgerEntry`), `DELETE /ledger/{id:guid}` (`deleteLedgerEntry`).

### Calendar, Portfolio Lists, and Summaries
- `GET /calendar?from={date}&to={date}` (`getCalendar`) — Active houses and their non-cancelled bookings and tenancies over 1–100 days (`to` exclusive), flagging double-booked stays.
- `GET /maintenance?doneSince={date}` (`listAllMaintenance`) — Open tasks across all active houses plus tasks completed on or after `doneSince`.
- `GET /tenancies` (`listAllTenancies`) — All tenancies across active houses with rent schedules.
- `GET /people` (`listPeople`) — All guests and tenants across active houses (no query parameter so names are not placed in URLs/logs).
- `GET /ledger?from={date}&to={date}` (`listAllLedger`) — Ledger entries across active houses for 1–366 days.
- `GET /money?from={date}&to={date}` (`getMoney`) — Income, costs, net, monthly breakdown, category breakdowns, and per-house totals grouped by currency (most houses first) for 1–366 days. Confirmed bookings are prorated evenly per night (`(GrossAmount - Fees) / Nights`) when their currency matches the house currency.
- `GET /summary?currency={code}` (`getPortfolioSummary`) and `GET /houses/{id:guid}/summary` (`getHouseSummary`) — Computes 12-month monthly figures, month/YTD income/costs/net, short-let occupancy (deduplicating double-booked nights), 12-full-month pre-mortgage ROI (for non-`OwnUse` houses with `PurchasePrice > 0`, positive income, and a first record before the 12-month window), all upcoming items (next `30` days, including check-ins/outs, move-ins/outs, unpaid rents, and open maintenance), overdue/due-soon (`14` days) task counts, and per-house cards with channel request/problem/double-booking counters.

## Test of separate owners

`SeparateOwnersTests` calls every `/api/v1` endpoint as a user who is not the owner of a house, and checks that no answer contains the house and that nothing in it changes. It reads the endpoints from the running host, so a new endpoint is tested without being listed.
