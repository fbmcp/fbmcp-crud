# Real-estate API

Each signed-in user keeps their own houses here, with their bookings, tenancies, prices, maintenance tasks
and money.

## Resources

All under `/api/v1`. The OpenAPI document is [docs/api/real-estate.openapi.json](docs/api/real-estate.openapi.json).

| Path                                             | What                                                                                       |
| ------------------------------------------------ | ------------------------------------------------------------------------------------------ |
| `/houses`                                        | List (`?archived=true` adds archived houses), create. At most 500 per user.                |
| `/houses/{id}`                                   | Read, update, delete. Delete removes everything under the house.                           |
| `/houses/{houseId}/bookings[/{id}]`              | Bookings. One that is not cancelled may not overlap another or a tenancy (409).            |
| `/houses/{houseId}/bookings/{id}/contact`        | The guest's email, phone and message, when a platform gave them.                           |
| `/houses/{houseId}/channel`                      | The booking platforms: GET the state, POST puts the house on them, DELETE takes it off.    |
| `/houses/{houseId}/channel/link`                 | POST: the one-time address of Channex's page, where the owner links Airbnb or Booking.com. |
| `/houses/{houseId}/channel/check`                | POST: ask the platforms for news now.                                                      |
| `/houses/{houseId}/channel/requests/{id}/answer` | POST: say yes or no to a guest who waits on Airbnb.                                        |
| `/calendar?from=&to=`                            | Who holds the nights of all active houses, for at most 100 days.                           |
| `/houses/{houseId}/tenancies[/{id}]`             | Long lets. They hold nights as bookings do (409).                                          |
| `/houses/{houseId}/tenancies/{id}/rents`         | POST marks one month's rent as paid.                                                       |
| `/houses/{houseId}/prices`                       | GET: every night of `from`..`to` with its price. PUT: sets a range.                        |
| `/houses/{houseId}/maintenance[/{id}]`           | Maintenance tasks. `?open=true` lists the planned and in-progress ones.                    |
| `/houses/{houseId}/ledger[/{id}]`                | Income and costs other than bookings.                                                      |
| `/maintenance?doneSince=`                        | The open tasks of all active houses, and those done since a day.                           |
| `/tenancies`, `/ledger?from=&to=`                | The tenancies and the ledger of all active houses. Read only.                              |
| `/people`                                        | Every guest and tenant of all active houses, for the search. Read only.                    |
| `/money?from=&to=`                               | Income, costs and profit of a period, per currency: by month, by category and by house.    |
| `/summary`                                       | The portfolio figures, the 12 months, what is coming up, one line per house.               |
| `/houses/{id}/summary`                           | The same for one house.                                                                    |

## A house

- `currency` is required (three capitals). Every amount of the house is in it.
- `placeId` is the area it is in, an id from fbmcp-c's place list, such as `dubai/marsa-dubai`. It is stored as given:
  this API does not know the list. daph uses it to compare the house with its market. The postcode is optional.
- `squareFeet` is always square feet; `sizeUnit` says how the owner wants to see it.
- `currentValue` is the owner's own estimate.
- `nightlyRate` and `minNights` are the usual price and shortest stay; only nights that differ are stored.
  Setting a price leaves the shortest stay as it is, and the other way round; `reset` goes back to the usual ones.
- `timeZone` is an IANA name. `latitude` and `longitude` come together or not at all.

## Rules

- A row belongs to the token's `sub`. Another user's house is a 404.
- Bookings and tenancies share one calendar. Every write to it first locks the house's row (`HouseCalendar`), so two
  saves at once cannot take the same nights. The day a stay ends is free. A tenancy without an end holds every later night.
- A tenancy's rents are worked out from its dates and `rentDay` (31 is the last day of a shorter month), from the month
  it was entered here. A paid rent is one income entry in the ledger, unique per tenancy and month; deleting the entry
  makes the rent unpaid. Deleting the tenancy keeps the entries.
- A task saved as done gets today as its completion day if none is given. With an actual cost, it gets one linked
  cost in the ledger (category maintenance), kept in step with the task and deleted with it.
- A repeating task (monthly, quarterly, yearly) makes the next task the first time it is marked done.

## Booking platforms

A house can be sold on Airbnb, Booking.com and others through [Channex](https://channex.io), a channel manager. Every
record has one owner, so there is nothing to merge:

- **A platform's booking belongs to the platform.** It is copied here with its `source`. Here only the notes change;
  other edits are ignored, and a delete is a 409.
- **Everything else belongs to this API**: bookings entered here, tenancies, prices and shortest stays. The platforms get
  free nights and prices only, never a guest or a tenant.

```mermaid
sequenceDiagram
  participant U as Owner
  participant A as API
  participant Q as channel_changes
  participant W as ChannelWorker
  participant C as Channex
  U->>A: save a booking, tenancy or price
  A->>Q: which nights changed (same transaction)
  C-->>A: POST /api/v1/channel-events (only wakes the worker)
  loop every 2 s if something waits, else every minute
    W->>C: read the waiting bookings, oldest first
    W->>A: save each one, then acknowledge it
    W->>Q: which nights changed
    W->>C: send those nights as they are now
  end
```

- The worker reads bookings before it sends anything. A night freed here may just have been sold there, and must not open
  again. If the bookings cannot be read, nothing is sent; if one booking cannot
  be read, its house still closes taken nights but opens none, until that booking or a later version of it is read.
- The queue says which nights changed, not to what. The value is read when it is sent, so an old one never wins.
- What fails stays in the queue and is tried again, after 30 seconds and up to an hour. `channel` shows the error. When
  the bookings cannot be read, all calls wait, up to 5 minutes or as long as Channex asks.
- Taken nights go before prices. A house opens only after its prices are known. A night without a price is not for sale.
- Once a day, after 02:00 of the house's time, all 500 days are sent again.
- A platform can sell a night before it hears that it is taken. That booking is saved, and both get `doubleBooked`.
- A booking typed in earlier for the same platform and days becomes the platform's, and keeps its notes.
- Airbnb gives the payout, so its fee is added back to get what the guest paid. This needs Airbnb's booking amount in
  Channex to be "Payout Amount". The other platforms give the guest's price.
- A booking in another currency than its house fills its nights, but its money is left out of the figures.
- To connect, a house needs: short let, a usual price, guests, time zone, email, phone, address, city and country. The most
  guests are sent once, when it is first connected. The currency cannot change after that.
- Taking a house off closes every night there. Changes to bookings already made still arrive.
- One running copy of the API does this at a time (a PostgreSQL advisory lock). A booking for a property that no house has
  stays unacknowledged at Channex, because another installation may use the same account.

### Linking an account

An owner links their account on Channex's own page, which daph opens in a frame. The key for it works once and shows only
that owner's houses: each owner has their own group at Channex (`channel_owners`), named without any personal detail.

A new account already has bookings, and they must be here before a night opens:

1. Asking for the page closes every night, unless another account of the house was read before (`nights_held`).
2. Once a minute the worker lists the linked accounts (`channel_accounts`). It asks an account that is switched on, once,
   for its future bookings. An Airbnb account that does not give the "Payout Amount" is not read until it does.
3. The bookings arrive like new ones. One the owner had typed in, with the same dates and platform, becomes the platform's.
4. Channex does not say when it is done, so the nights open 3 minutes after it was asked.

### Guests who wait

On Airbnb a guest can ask to book, to change a booking, or a question. The worker keeps the ones not answered in
`channel_requests`; requests to book and questions leave after 24 hours, when Airbnb stops waiting. A yes is refused while
the nights are taken here. If it was already decided on Airbnb, that first answer stays and the owner is told.

Settings: `Channex:ApiKey` (without it nothing runs), `Channex:BaseUrl` (https; Channex's test system by default) and
`Channex:WebhookSecret` (at least 32 characters; without it there is no `channel-events` address and bookings are asked for
once a minute). In Channex, make one global webhook for the event `booking` to `/api/v1/channel-events`, without data, with
the secret in the header `X-Channex-Webhook-Secret`.

The tests run against a stand-in written from Channex's documentation (`StandInChannex`). It is no proof of how
Channex itself behaves: that takes its test system.

## Figures

- Money is never added across currencies. The portfolio's money figures are of the houses in one currency:
  `/summary?currency=AED`, or without it the currency most houses are in. `currencies` lists them all. Counts, occupancy,
  coming up and the lines per house cover every house.
- Income: confirmed bookings after fees, spread over their nights, plus ledger income (paid rent is there).
- Costs: ledger costs.
- Occupancy: nights with a guest or a tenant over available nights, short-let houses only.
- Return (`roi`): income less costs over the purchase price, for the last 12 full months (this month is left out). The
  mortgage is not a cost here; it is given beside it. The portfolio's adds up the amounts and the prices of the houses
  that have one. It is optional: a house has none when it is for own use, has no purchase price or no income, or when
  its first confirmed booking or ledger entry is later than the first of the 12 months.
- Coming up: guests and tenants arriving and leaving, unpaid rents and open tasks in the next 30 days, and every
  overdue rent and task (at most 50).
- Due soon: open tasks due within 14 days. Archived houses are left out of the portfolio figures.
