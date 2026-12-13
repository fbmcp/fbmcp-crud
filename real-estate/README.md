# Real-estate API

Each signed-in user keeps their own houses here, with their bookings, maintenance tasks and money. daph's My houses
sector is its only client.

## Resources

All under `/api/v1`. The OpenAPI document is [docs/api/real-estate.openapi.json](docs/api/real-estate.openapi.json).

| Path                                   | What                                                                         |
| -------------------------------------- | ---------------------------------------------------------------------------- |
| `/houses`                              | List (`?archived=true` adds archived houses), create. At most 500 per user.  |
| `/houses/{id}`                         | Read, update, delete. Delete removes everything under the house.             |
| `/houses/{houseId}/bookings[/{id}]`    | Bookings. Two that are not cancelled may not overlap (409).                  |
| `/houses/{houseId}/maintenance[/{id}]` | Maintenance tasks. `?open=true` lists the planned and in-progress ones.      |
| `/houses/{houseId}/ledger[/{id}]`      | Income and costs other than bookings.                                        |
| `/summary`                             | The portfolio figures, the 12 months, what is coming up, one line per house. |
| `/houses/{id}/summary`                 | The same for one house.                                                      |

## Rules

- A row belongs to the token's `sub`. Another user's house is a 404.
- A task saved as done gets today as its completion day if none is given. With an actual cost, it gets one linked
  cost in the ledger (category maintenance), kept in step with the task and deleted with it.
- A repeating task (monthly, quarterly, yearly) makes the next task the first time it is marked done.

## Figures

- Income: confirmed bookings after fees, spread over their nights, plus ledger income.
- Costs: ledger costs.
- Occupancy: booked nights over available nights, short-let houses only.
- Yield: the net of the last 12 months over the purchase price.
- Coming up: arrivals, departures and open tasks in the next 30 days, and every overdue task (at most 50).
- Due soon: open tasks due within 14 days. Archived houses are left out of the portfolio figures.
