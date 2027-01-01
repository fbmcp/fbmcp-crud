# Hotels API

`hotels/` (`Fbmcp.Crud.Hotels.Api` and `Fbmcp.Crud.Hotels.Data`) manages per-owner hotel reference data: properties with room inventory and operating seasons, monthly KPI budgets/targets, and calendar/comp-set events.

All records are scoped to `HotelProperty.OwnerId` (`ClaimsPrincipal.Caller()`). Requests targeting a property owned by another user return `404 Not Found`. All endpoints live under `/api/v1` and require the permission `records.use`.

## Data Model (`HotelsDbContext`)

Tables (snake_case):

- `properties` (`HotelProperty`): `Id`, `OwnerId` (max 128), `Code` (max 64), `Name` (max 160), `TotalRooms`, `Currency` (max 8, default `"EUR"`), `SeasonStart` (`DateOnly?`), `SeasonEnd` (`DateOnly?`), `CreatedAt`. Unique index on `(OwnerId, Code)`. Deleting a property cascades to budgets and events.
- `budgets` (`HotelBudget`): `Id`, `PropertyId`, `Month` (max 7, `YYYY-MM`), `TargetOccupancy`, `TargetAdr`, `TargetRevPar`, `BudgetRevenue`, `BudgetGop`, `CreatedAt`. Unique index on `(PropertyId, Month)`.
- `events` (`HotelCalendarEvent`): `Id`, `PropertyId`, `StartDate`, `EndDate`, `Title` (max 160), `Category` (max 48, default `"event"`), `CompSetRate` (`decimal?`), `Notes` (max 1000), `CreatedAt`. Index on `(PropertyId, StartDate)`.

## Endpoints (`/api/v1`)

### Properties (`/api/v1/properties`)
- `GET /properties` — Lists the signed-in user's properties ordered by `Code`.
- `POST /properties` — Creates a property (`Code`, `Name`, and `TotalRooms >= 0` required; `Currency` uppercased, defaults to `"EUR"`). Returns `409 Conflict` if `(OwnerId, Code)` already exists, or `201 Created`.
- `PUT /properties/{id:guid}` — Updates a property owned by the caller.
- `DELETE /properties/{id:guid}` — Deletes a property and cascades to its budgets and events (`204 No Content`).

### Monthly Budgets (`/api/v1/properties/{propertyId:guid}/budgets`)
- `GET /properties/{propertyId:guid}/budgets` — Lists monthly budgets for an owned property ordered by `Month`.
- `POST /properties/{propertyId:guid}/budgets` — Upserts a budget for `(PropertyId, Month)`. Validates `Month` format (`YYYY-MM`, length 7 with `'-'` at index 4) and returns `200 OK`.
- `DELETE /properties/{propertyId:guid}/budgets/{budgetId:guid}` — Deletes a budget belonging to an owned property (`204 No Content`).

### Calendar Events (`/api/v1/properties/{propertyId:guid}/events`)
- `GET /properties/{propertyId:guid}/events` — Lists events for an owned property ordered by `StartDate`.
- `POST /properties/{propertyId:guid}/events` — Creates an event (`Title` required, `EndDate >= StartDate`, `Category` defaults to `"event"`). Returns `201 Created`.
- `DELETE /properties/{propertyId:guid}/events/{eventId:guid}` — Deletes an event belonging to an owned property (`204 No Content`).
