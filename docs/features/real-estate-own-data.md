# Own Data, Guests' Details and Deleted Accounts

How the houses (`Fbmcp.Crud.RealEstate.Api/Leaving/`) and the conversations (`messages/src/Fbmcp.Messages/Leaving/`) hand out and delete personal details.

## The Copy of an Owner's Data

`POST /api/v1/own-data` gives the signed-in user everything about them, row by row: houses, stays, guests, money, tasks, reviews, people who help, and in `fbmcp-messages` the conversations. People who help others also get what was shared with them. Only `fbmcp-gateway` may call it, with a sign-in of the last 15 minutes.

`HousesOwnData` and `MessagesOwnData` name every table of their database. A test fails when one is missing. Where a row says who did something, the copy has that person's email address and not their internal number.

## A Guest Who Asks

An owner can give a guest a copy of their details, or delete them. Both are at `/houses/{houseId}/bookings/{id}/person` and `/houses/{houseId}/tenancies/{id}/person`. They cover all stays of the same person with this owner. People who help an owner get `404`.

- **Copy** (`GET`): names, contacts, nights, amounts, notes, reviews, and for tenants the rents. The messages come from `GET /api/v1/conversations` of `fbmcp-messages`.
- **Delete** (`DELETE`): takes out the name, contacts, notes, the platform's number, the words of reviews, and the conversations. The nights, the amounts and the scores stay, because the owner's accounts need them. It cannot be undone. While a stay is not over, the answer is `409`.

The stay gets a mark (`ForgottenAt`, `forgotten` in the API). The database itself empties the details of a row with this mark and lets nobody fill them again, so news that a platform sends later cannot bring the person back.

What the owner wrote about the guest elsewhere, such as in a task, stays. The booking platform keeps its own copy, for which the platform is responsible.

## Keeping Periods

They run once a day and count for every owner. `GET /api/v1/keeping-periods` shows them.

| Setting | Default | Counted from | What is deleted |
| --- | --- | --- | --- |
| `Keeping:GuestsDays` | `1095` | The day the guest left | The guest's details, as above |
| `Keeping:TenantsDays` | `2555` | The day the tenant moved out | The tenant's details, as above |
| `Keeping:CodeViewsDays` | `365` | The day | Who looked at a code of a house |
| `Keeping:SupportVisitsDays` | `365` | The day the permission ended | When support could look at a house, and when it did |
| `Keeping:MessagesDays` (`fbmcp-messages`) | `365` | The day the message was written | The message, and the conversation with its last one |

## A Deleted Account

`fbmcp-accounts` leads the deletion, and each service asks it whom to forget (`Accounts:Url`).

1. `HousesLeaver` stops selling the houses. Nothing is deleted before the platforms know that the nights are closed.
2. The database function `forget_person` deletes the houses with everything in them, the people, the helpers' rights and invitations, and takes the user out of houses where they helped.
3. The properties at Channex are deleted. Until that is done, the service answers that it still waits.
4. `fbmcp-messages` deletes the conversations.

A house that others own too stays with them, with everything in it. The user is taken out of its owners. When nobody is left who owns it, it is deleted like the user's own houses, and `fbmcp-accounts` destroys its key too.

Other owners keep everything. Where the user had helped them, they see no name any more.

A property that Channex no longer has is skipped. That happens when the database was brought back from a backup made before the deletion.
