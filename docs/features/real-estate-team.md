# People Who Help an Owner, or Own with Them

An owner can let others help with a house. What each of them may do is kept per house in this service and nowhere else: the same user can own two houses and clean a third. The code is in `Team/`, `Support/`, `Codes/`, `Cleanings/` and `Assigned/` of `Fbmcp.Crud.RealEstate.Api`.

## Who May Do What

| | Owner | Coordinator | Cleaner |
| --- | --- | --- | --- |
| Name, address, days when guests come and go | Yes | At assigned houses | At assigned houses, only as cleanings |
| Name of a guest or tenant, number of guests | Yes | Yes | No |
| Phone and email of a guest or tenant | Yes | With `seesContacts` | No |
| Codes of doors and lockers | Yes | With `seesCodes` | With `seesCodes` |
| Tasks | Everything | See, add, mark done, write notes | Report a problem |
| Cleanings | See, mark done | See, mark done | See, mark done |
| Bookings, prices, the house, money, reviews, messages, platforms | Yes | No | No |

- `HouseAccess` decides for owners and `TeamAccess` for everyone who helps. Both ask the database at each request, so what an owner takes away is gone at the next request.
- An archived house is closed for everyone who helps.
- No answer to a coordinator or cleaner has a cost in it, also not as an empty field.
- A house that the caller does not help with answers `404`.

### The Same Rules in the Database

Requests under `/assigned` use an account of their own, `fbmcp_crud_team`. It has only the columns that someone who helps may see, and row rules for the role at each house. A cleaner gets no row of bookings, tenancies or tasks, whatever a query asks for.

- It has no right to the columns with costs, emails, phones and codes.
- `team_contact(uuid)` and `team_code(uuid)` are database functions that give out one contact or one code after checking the right. `team_code` writes down who looked.
- A task can only be changed from open to done. What follows, such as the next repeat and the expense, is made by the background worker.

## Owners Together

Several people can own a house with the same rights, for example a couple or a company. The invitation to it has the role `co-owner`.

- Houses that are owned together belong to an id of their own, which is no user's (`House.OwnerId`). The table `co_owners` lists the people behind it. Two owners who share other houses with a third person have another id for those. A user's own houses stay under the user's id.
- Each owner sees and changes everything in the house, and can invite people to help.
- One of them manages the houses. Only that person can delete a house, and add or remove owners. When they go, whoever has owned the longest manages.
- Whoever goes sees nothing from the next request on. Their open invitations and support codes for the houses end at that moment. People who already help go on helping.
- At most 20 people own a house together.
- The last owner cannot stop owning. They delete the house instead.

### How a House Is Shared (`HouseSharing`)

1. Nothing changes until the invited person accepts. Then the houses move to the id of the group, all or none.
2. The move works with the rights of the owner who sent the invitation. The database function `give_houses` refuses a house that they do not manage.
3. Everything that is encrypted in the house is encrypted anew with the key of the group. The rest gets its new owner from the triggers.
4. Guests and tenants of the houses become people of the group. Somebody who stayed at a shared house and at another one of the same owner is two people from then on.
5. People who help at the houses go on helping.
6. `fbmcp-messages` hears of each conversation of the house and encrypts it anew for the group ([real-estate-conversations.md](./real-estate-conversations.md)).

A house that is on sale at booking platforms answers `409`. The owner disconnects it first and connects it again afterwards. Adding an owner to all houses of a group moves nothing, so this does not apply there.

Each step can be done again. When something breaks off, accepting once more finishes it.

### The Same Rule in the Database

The row rules compare `owner_id` with a list, `fbmcp.owners`. The function `owners_of` makes it from `co_owners` for the signed-in user at each request. The users' account cannot write `co_owners`.

## Support Access (`Support/`)

The people who run the portal see nobody's houses. An owner can let one of them look.

1. `POST /support/visits` takes houses of the same owners and 1, 24 or 72 hours. It needs a sign-in of the last 15 minutes. The answer has a code of 12 letters and digits, once. The database holds only its hash. At most 5 visits are open at a time.
2. The owner tells the code to support. `POST /support/desk` ties the visit to the first person who uses it, who needs the permission `support.use` and a sign-in of the last 15 minutes. Nobody can use it on their own houses.
3. `GET /support/desk/{visit}/houses/{house}` shows one house until the time is over or the owner ends it.

- **Support sees**: name, city, country, type, prices and size of the house, its connection to the platforms with the kind of error, the dates, state and amounts of stays, totals of money by month, and the category and state of tasks, cleanings and reviews.
- **Support never sees** what is encrypted: names, contacts, codes, notes, words of reviews and facts. Messages, the street address, the platform's booking numbers and the platform's own words in an error are left out too.
- **Support can change nothing.** It works with the team's database account, which reaches a visited house only through the functions `support_open`, `support_visits_open` and `support_house`. `support_house` checks the visit and writes the look down in the same step.
- The owners read each look with `GET /support/visits`. The service's log names the person of the staff.

## Invitations

1. `POST /team/invitations` takes an email address, a role, houses, and what the person may also see. The role `co-owner` is for houses that the caller manages and has no further rights to pick. The houses of one invitation have the same owners. It needs a sign-in of the last 15 minutes, and so does `PUT /team/people/{id}`. Taking rights away from someone completely (`DELETE /team/people/{id}`) does not.
2. `fbmcp-accounts` sends the email. Nothing that the owner typed is in it. When no email can be sent, the answer is `503` and nothing is kept.
3. The link holds a secret of 32 random bytes behind the `#` of the address, which a browser sends to no server. The database holds only its hash.
4. `POST /team/invitations/accept` works once, within 7 days, and only for an account whose confirmed email address is the one that was invited (`409` for another account). The answer has the role. An unknown, used or old secret is `404`.

An owner can have 200 people and send 30 invitations in 24 hours. Without `Accounts:Url` nobody can be invited.

Someone who made an account only to help has the role `member` at `fbmcp-a`. When they save their first own house, this service asks `fbmcp-a` to make them an owner (`viewer`).

## Codes

A house has up to 50 codes, each with a label. Labels and codes are encrypted with the owner's key. The list for people who help has only the labels. Each look at a code by one of them is kept in `code_views`, and the owner reads it with `GET /team/code-views`.

## Cleanings

- A house with at least one cleaner has a cleaning for each confirmed booking and each tenancy with an end, on the day they leave.
- Database triggers note a house in `cleaning_wishes` when its stays or its cleaners change. `TeamWork` compares the stays with the cleanings and adds, moves or cancels what is different.
- `urgent`: the next guest arrives the same day. `late`: it is still open on a later day.
- A cleaning that is done stays done when the stay changes, unless the guests leave later than before.

### Notices

Each cleaner of the house gets a notice when a cleaning is new, moved, cancelled or became urgent, and one from 18:00 at the house for the cleanings of the next day. When a house gets its first cleaner, the cleanings of the stays that are already there cause no notices.

- The portal reads them with `GET /assigned/notices`.
- `TeamWork` also sends an email, 10 minutes later, so that changes made together are one email. It has numbers only: no house, no day and no guest.
- What was seen in the portal in the meantime is not sent, except the reminder for the next day.
- Notices are removed after 90 days.

## Endpoints (`/api/v1`)

For the owner:

- `GET /team` (`getTeam`) — Who helps, which invitations are open, and who owns houses with the caller.
- `DELETE /team/co-owners/{id}` (`removeCoOwner`) — Takes the houses from another owner, or from oneself.
- `GET`, `POST /support/visits` (`listSupportVisits`, `allowSupport`), `DELETE /support/visits/{id}` (`endSupportVisit`).
- `PUT /team/people/{id}` (`updateTeamPerson`) — Replaces the name and all houses of a person. `DELETE` (`removeTeamPerson`) takes everything away, also an open invitation to the same address.
- `POST /team/invitations` (`inviteToTeam`), `DELETE /team/invitations/{id}` (`cancelInvitation`).
- `GET /team/code-views?page&pageSize` (`listCodeViews`) — Who looked at which code, the latest first.
- `GET`, `POST /codes/{houseId}` (`listCodes`, `createCode`), `PUT`, `DELETE /codes/{houseId}/{id}` (`updateCode`, `deleteCode`).
- `GET /cleanings?from&to` (`listCleanings`) — At all houses, for 1–100 days. `PUT /cleanings/{id}/done` (`setCleaningDone`) marks one done or open.
- `GET`, `POST /houses/{houseId}/maintenance/{id}/notes` (`listTaskNotes`, `addTaskNote`) — What was written about a task: up to 200 notes of 2,000 characters.

For everyone with an account:

- `POST /team/invitations/accept` (`acceptInvitation`).

For support:

- `GET`, `POST /support/desk` (`listOpenSupportVisits`, `openSupportVisit`), `GET /support/desk/{visit}/houses/{house}` (`getSupportHouse`).

For people who help, all about the houses they help with:

- `GET /assigned/houses` (`listAssignedHouses`) — With the role and the rights at each.
- `GET /assigned/cleanings?from&to` (`listAssignedCleanings`), `PUT /assigned/cleanings/{id}/done` (`setAssignedCleaningDone`).
- `GET /assigned/stays?from&to` (`listAssignedStays`), `GET /assigned/stays/{id}/contact` (`getAssignedContact`).
- `GET /assigned/codes` (`listAssignedCodes`), `POST /assigned/codes/{id}/view` (`viewAssignedCode`).
- `GET /assigned/tasks` (`listAssignedTasks`), `POST /assigned/houses/{houseId}/tasks` (`addAssignedTask`), `POST /assigned/tasks/{id}/done` (`finishAssignedTask`), `GET`, `POST /assigned/tasks/{id}/notes` (`listAssignedTaskNotes`, `addAssignedTaskNote`).
- `POST /assigned/houses/{houseId}/problems` (`reportProblem`) — Becomes a task of the owner.
- `GET /assigned/notices` (`listNotices`), `POST /assigned/notices/seen` (`markNoticesSeen`).

## Settings

- `ConnectionStrings:Team` — The account `fbmcp_crud_team`. The setup step gives it its rights and needs `Database:TeamAccount`.
- `Accounts:Url` — `fbmcp-accounts`, which sends the emails. Empty: no invitations, and notices only in the portal.

## Tests

- `TeamTests` goes through invitations, roles, codes, tasks, cleanings and notices.
- `CoOwnerTests` shares houses, removes owners, and looks for what was left under the old key.
- `SupportTests` uses codes, and looks for everything that support must not see in the answer.
- `CleaningPlanTests` compares stays and cleanings without a database.
- `SeparateOwnersTests` makes every call as somebody who helps at another house, and checks that nothing of the house is in any answer. It also tries every table with the team's account.
