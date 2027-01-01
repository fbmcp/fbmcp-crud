# Real-Estate Guest Reviews

`real-estate/src/Fbmcp.Crud.RealEstate.Api/Reviews/` and `Channels/ChannelReviews.cs` read the reviews that guests wrote at Airbnb and Booking.com, sort them by subject, count them, suggest replies, and post a reply after the owner approved it.

The guest's name, the review, its translation, quotes and replies are encrypted in the database. Topics, scores and languages are not, because they are counted there.

## Configuration

| Key | Default | Notes |
| --- | --- | --- |
| `Channex:Reviews` | `true` | Reads reviews. Installs Channex's `channex_messages` app for each connected house. |
| `ReviewAi:SortUrl` | `""` | Address of an OpenAI-compatible server, without `/v1`. Several are separated by commas. Empty: reviews are stored and shown, but not sorted. |
| `ReviewAi:SortModel` | `reviews-sort` | The model's name there. |
| `ReviewAi:ReplyUrl` | `""` | Server that suggests replies and translates. Several are separated by commas. Needs `SortUrl`. Empty: no suggestions. |
| `ReviewAi:ReplyModel` | `reviews-reply` | The model's name there. |
| `ReviewAi:Key` | `""` | Sent to all of them as a Bearer token. Secret. |

An admin can switch the models off for the whole installation (`GET`/`PUT /api/v1/ai/reviews`, [shared-hosting.md](./shared-hosting.md)). Reviews then still arrive; nobody sorts them and no reply is suggested. Replies that are already there stay.

## Data Model

- `reviews`: One row per review (`Id` is Channex's). House, booking when known, platform, guest's name, text, scores out of 10, language, English translation, what the sorting found, and the reply with its state (`none`, `ready`, `sending`, `sent`, `posted`, `discarded`).
- `review_mentions`: The subjects of a review (`ReviewId`, `Topic`, `Good`, `Quote`).
- A review that Airbnb still hides is stored without its text, scores and guest's name, and is in no figure.
- Of a reply written at the platform only the fact that it exists is stored. The text of a reply written here is deleted once the platform shows the reply; who approved it and when is kept.

## Reading (`ChannelReviews`)

1. The newest reviews of all houses are read after a `review` announcement. Once a day the reading goes back 120 days, to find changes and reviews whose announcement was lost.
2. All reviews of one house are read when an account of it is linked, again one hour and one day later (Channex may take a while to fetch the old ones), after an `updated_review` announcement, and every 30 days. Reading only adds and changes reviews. One that Channex no longer lists is kept, also after an account is linked or unlinked; reviews go only with their house.
3. Calls use the allowance of the calls that can wait. Their failures and pauses are kept apart, so a failure in reviews never holds back a night, a price or a booking.

## Sorting and Counting

- `ReviewWork` claims one review at a time (`FOR UPDATE SKIP LOCKED`, for 10 minutes). Each address has a loop of its own that takes the next one when it is done, so an address named twice gets two at a time. A `SortUrl` sorts, the newest reviews first. A `ReplyUrl` suggests and translates replies. An answer that is no use is tried 5 times, further and further apart. While a server is down, its loop waits a minute, the others go on, and no try is counted.
- The model picks subjects from a list (`ReviewTopics.Known`, and the owner's own subjects) and gives a quote for each. A subject whose quote is not in the review is dropped. At most the first 6,000 characters of a review are sent.
- The code counts, over the last 12 months: `keeps-coming-up` from 3 complaints, `goes-well` from 3 praises that are at least 80% of all, `goes-wrong` from 1 complaint.
- A complaint about `safety` is urgent, also when the model does not say so. It is brought up for 30 days, until the owner marks it as dealt with.
- Once a maintenance task with the same `ReviewTopic` is done, the complaints from before that day no longer count.
- Subjects that the owner set are never sorted again.

## Replies

- A suggestion is written for a review of the last 30 days that has a text, is not answered, and still takes a reply. A separate request translates it to English.
- A text with a link, an e-mail address or a phone number is refused, as is one over 1,000 characters.
- When the guest changes the review, an untouched suggestion is written again. A text of the owner stays and is marked `outdated`.
- `POST /reviews/{id}/reply` is the only code that posts. It takes the exact text that the owner approved. One conditional update moves the review to `sending`, so pressing twice posts once.
- When Channex does not answer, the reply stays `sending` for an hour. Then the house's reviews are read. If the platform shows no reply, or the review is no longer listed, the owner can post again, and `error` says to look at the platform first, because posting again could show it twice. Nothing is sent again by itself.
- A posted reply that the platform does not show after 3 days can be posted again.

## Endpoints (`/api/v1/reviews`)

- `GET /` (`listReviews`) — Filters `houseId`, `topic` with `good`, `urgent`, `replyReady`; a page has `items` and `total`. With a `topic` it lists exactly the reviews that the figures count.
- `GET /summary?houseId=` (`getReviewSummary`) — Scores per platform, counts per subject, what keeps coming up, dangers and replies ready.
- `PUT /{id}/topics` (`setReviewTopics`), `POST /{id}/seen` (`markReviewSeen`).
- `PUT /{id}/reply` (`saveReviewReply`), `DELETE /{id}/reply` (`discardReviewReply`), `POST /{id}/reply` (`postReviewReply`).

Another owner's review is `404`. `GET /summary` of the portfolio has `urgentReviews`, `reviewProblems` and `repliesReady` for each house.
