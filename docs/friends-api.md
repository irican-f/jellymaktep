# JellyMaktep friends: API contract

Users of the same server become friends (request, then accept) and browse each other's ratings. Nothing about
a user is visible to someone who is not their accepted friend. Verified live on Jellyfin 12.1 between two users.

Conventions as in [notifications-api.md](notifications-api.md): Jellyfin token on every call (`401` without),
PascalCase, null properties omitted, Guids as 32 lower-case hex digits, ISO 8601 UTC dates, request bodies read
case-insensitively. Every endpoint acts as the calling user.

## Types

`UserCard`: `{ "UserId", "Name", "PrimaryImageTag"?, "Since", "RatingCount"? }`. `RatingCount` is only on `Friends` entries: the ratings of that friend the caller can see (same number as the profile). `PrimaryImageTag` is omitted when the user has
no avatar; the image is Jellyfin's user image (`/UserImage?userId=<UserId>&tag=<PrimaryImageTag>`).

`State` (lower case): `none`, `friend`, `sent` (I asked them; **also a request they declined**: the sender is
never told), `received` (they asked me).

## Friends and requests

### `GET /JellyMaktep/Friends`

```json
{
  "Friends":  [{ "UserId": "d8dd…", "Name": "fladder2", "Since": "2026-12-16T11:44:35.41Z" }],
  "Received": [{ "UserId": "…", "Name": "…", "PrimaryImageTag": "…", "Since": "<request date>" }],
  "Sent":     [{ "UserId": "…", "Name": "…", "Since": "<request date>" }]
}
```

`Friends.Since` is when the friendship was accepted. Users deleted from the server are left out.

### `GET /JellyMaktep/Friends/Search?name=<text>`

`200` `[{ "UserId", "Name", "PrimaryImageTag"?, "State" }]`, by name, at most 20.

- `name` is trimmed and needs **at least 2 characters** (`400` otherwise): no listing of everyone.
- Case-insensitive substring of the user name. Only **enabled** users, never the caller. Users hidden from the
  login screen are found too: that setting protects a public server's login page, not friendships within it.
  Friends are included with `State: "friend"`.
- Nothing else about a user is returned.

### Actions

| Method | Route | Result |
|---|---|---|
| POST | `/JellyMaktep/Friends/Requests/{userId}` | `200` `{ UserId, Name, PrimaryImageTag?, State }` |
| POST | `/JellyMaktep/Friends/Requests/{userId}/Accept` | `204`; `404` when no pending request from that user |
| POST | `/JellyMaktep/Friends/Requests/{userId}/Decline` | `204`; `404` when no pending request from that user |
| DELETE | `/JellyMaktep/Friends/Requests/{userId}` | cancel my request: `204`; `404` when none |
| DELETE | `/JellyMaktep/Friends/{userId}` | remove a friend: `204`; `404` when not friends. No notification |

**Request** (`POST …/Requests/{userId}`):

- `400` to oneself; `404` unknown or disabled user (the same users Search finds).
- New request: `State: "sent"`, and the other user gets a `friend.request` notification.
- Already sent (or still pending): `State: "sent"`, nothing sent again (idempotent).
- Already friends: `State: "friend"`.
- The other user had asked me (pending, or a request of theirs I declined): we become friends, `State:
  "friend"`, they get `friend.accepted`, my `friend.request` notification from them is marked read.

**Decline is discreet.** The sender is not notified and keeps seeing the request in `Sent` / `State: "sent"`
(they may cancel it). For **30 days** from the decline a new request from the same sender to the same user is
answered `200 State: "sent"` but reaches nobody. After 30 days the decline is forgotten (the sender's request
disappears from `Sent`) and a new request goes through. Cancelling a declined request removes it from the
sender's `Sent` but keeps the 30-day block.

**Accept** notifies the sender with `friend.accepted`. Accept, decline and cancel mark the related
`friend.request` notification read (the receiver's).

## What friends see

Only the user themselves and their accepted friends. For anyone else: `403` (`404` for an unknown user id).
A friend sees **all** of the user's ratings, score and comment, limited to titles **both** of them can access
(the owner's library access and the viewer's).

### `GET /JellyMaktep/Users/{userId}/Profile`

```json
{ "UserId": "d8dd…", "Name": "fladder2", "PrimaryImageTag": "…", "RatingCount": 4, "FriendsSince": "2026-12-16T11:44:35.41Z" }
```

`RatingCount` is what the caller can see (matches the `reviewsOf` grid total). `FriendsSince` is omitted on
one's own profile.

### `GET /JellyMaktep/Items?reviewsOf=<userId>&…`

The titles `<userId>` rated, as full Jellyfin items seen by the **caller** (caller's access, `UserData` and
played state: "not seen by me" is `filters=IsUnplayed`). Same parameters and `BaseItemDtoQueryResult` as the
rest of `/JellyMaktep/Items` (see README): `includeItemTypes`, `genres`/`genreIds`, `filters`, `parentId`,
`fields`, `startIndex`/`limit` (paged on the server, `TotalRecordCount` is the whole set), and so on.

- `sortBy` (first value wins for the custom ones):
  - `TheirScore`: by their score (default `sortOrder=Descending`), ties by `SortName`.
  - `DateRated`: by when they last saved the rating (default descending, newest first), ties by `SortName`.
  - Any Jellyfin sort, e.g. `SortName`, `ProductionYear`, done by Jellyfin.
- `400`: `reviewsOf` with `reviewFilter` or `sortBy=MyScore`; `TheirScore`/`DateRated` without `reviewsOf`.
- `403` not self or friend; `404` unknown user. `reviewsOf=<my id>` is allowed (my own ratings).

### `POST /JellyMaktep/Users/{userId}/Reviews/Lookup`

Their score and comment for a page of the grid.

```json
{ "ItemIds": ["10829303689bc2df09cdb793eda674cc", "2b9dd96aeb28bda2952015670111f9d5"] }
```

`200` `[ReviewDto]` (as in `GET /JellyMaktep/Reviews/{itemId}`: `ItemId`, `Score`, `Comment`?, `CreatedAt`,
`UpdatedAt`) in request order; ids they did not rate, or that are outside the shared access, are left out.
At most 1000 ids (`400`). `403`/`404` as above.

## Notifications (bus)

Two new feed types in `GET /JellyMaktep/Notifications`, flat like the others:

| Type | Sent to | Fields |
|---|---|---|
| `friend.request` | the user asked | `UserId` (the sender), `Name` (sender's user name) |
| `friend.accepted` | the sender, when accepted | `UserId` (who accepted), `Name` |

They open the Amis page; the app writes the text. Their title key is the other user's id: a new one about the
same user within 24 h replaces the previous one. A live signal (`Reason: "Notification"`) goes out as for any
notification.

## Storage

`<config>/plugins/configurations/JellyMaktep/friends/friends.json`: one list of links `{From, To, Created,
AcceptedAt?, DeclinedAt?, Cancelled}` for the whole server, written atomically. Declines older than 30 days are
dropped on read.
