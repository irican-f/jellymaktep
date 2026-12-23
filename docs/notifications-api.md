# JellyMaktep notifications: API contract

One feed per user on the server: the user's notifications (JellyBot "ready", new titles in the library,
later others) and the admin's server messages, each with a read state shared by every device.
Ported from Moonbase's notification centre (GPL-3). Verified live on Jellyfin 12.1.

## Conventions

- Every endpoint needs a Jellyfin token: `Authorization: MediaBrowser Token="<token>"` (or an API key in
  the same header). No token: `401`. Admin-only endpoints with a non-admin token: `403`.
- JSON is serialized the way Jellyfin does it: **PascalCase** property names, **null properties are
  omitted**, Guids are 32 lower-case hex digits without dashes (`"67db7cddba89bde4c1472437a810663a"`),
  dates are ISO 8601 UTC (`"2026-12-16T10:42:13.1143186Z"`). Request bodies are read case-insensitively.
- Error bodies (`400`, `404`) are a plain string or Jellyfin's problem JSON; clients should only rely on
  the status code.

## Types

### FeedItem

| Field | Type | Present for | Meaning |
|---|---|---|---|
| `Id` | string | all | Notification id, or the message id for `message` |
| `Type` | string | all | `jellybot.ready`, `library.new`, `message`, `friend.request`, `friend.accepted` (unknown types may appear later: show a generic row or skip) |
| `Date` | date | all | When it entered the feed (a message: its creation, or its start if later) |
| `Read` | bool | all | Read state for the caller |
| `ItemId` | guid | notifications, `message` (optional) | The title to open. On a `message`: the admin's title, present only when the caller can see it (library access; omitted for a deleted item). On notifications: movie id; for episodes the id JellyBot sent (episode or series), for `library.new` episodes the series id |
| `SeriesId` | guid | episodes | Series id |
| `Name` | string | notifications | Movie or series name (data for the OS notification, not a sentence); for `friend.*` the other user's name |
| `UserId` | guid | `friend.*` | The other user (see [friends-api.md](friends-api.md)) |
| `Kind` | string | notifications | `Movie`, `SeasonComplete`, `NewEpisodes`, `NewBooks` (JellyBot's kinds); `Summary` for a `library.new` burst |
| `SeasonNumber` | int | episodes | When all episodes are in one season |
| `EpisodeNumbers` | int[] | episodes | Sorted episode numbers of that season |
| `BookUnits` | string[] | `NewBooks` | Labels of the tomes and chapters that arrived: `T04`, `Ch 1096`, `Ch 43.5`; `ItemId` is the first of them, no `SeriesId`. May be empty (a book without a number) or shorter than `Count` |
| `Count` | int | `library.new` episodes / `Summary` / `NewBooks` | Number of new episodes; for `Summary` the number of new things |
| `Title` | string | `message` | Admin title (may be empty) |
| `Body` | string | `message` | Admin text, Markdown (CommonMark, no images), at most 2000 chars |
| `Color` | string | `message` | `white`, `green`, `blue`, `yellow`, `red` |
| `Delivery` | string | `message` | `inbox` (counts as unread only), `popup` (show once, until read) or `banner` (on the home page while active and unread) |
| `ActionLabel`, `ActionUrl` | string | `message`, optional | Link button; both or neither; URL is http(s). With `ItemId`: no `ActionUrl`, `ActionLabel` optional |
| `Order` | int | `message` | Position in the admin list (0 = top, see `Admin/Messages/Order`). Priority: when several popups or banners are active and unread, clients show the lowest `Order` first |

Only `message` rows carry free text. The app writes the text of the others with its own strings.

`library.new` with `Kind: "Summary"` has no `ItemId`: more than 5 titles reached the user in one flush.

### FeedPage

```json
{
  "Items": [ FeedItem, ... ],
  "UnreadCount": 3,
  "Cursor": "639330135260594900",
  "NextBefore": "639330135101234567"
}
```

- `Items`: newest first.
- `UnreadCount`: unread notifications + unread active messages of the caller (whole feed, not the page).
- `Cursor`: opaque string, the newest entry of the **whole** feed (omitted when the feed is empty and no
  `after` was given). Store it and pass it as `after` on the next background check.
- `NextBefore`: present only when older entries remain past this page; pass it as `before` for the next page.

Cursors are opaque strings; do not parse them. They increase strictly per user, so two notifications made
in the same instant still get distinct cursors.

## Caller endpoints (always the calling user)

### `GET /JellyMaktep/Notifications?after=&before=&limit=`

- `after` (optional): only entries newer than this cursor (background check).
- `before` (optional): only entries older than this cursor (inbox paging).
- `limit` (optional, 1..100, default 50).
- `200` FeedPage; `400` for a bad cursor or limit.

Includes the caller's notifications (the newest 50 are kept per user) and the server messages active for
the caller now (audience, start and end applied on the server).

A message with a future start enters the feed at its start, with `Date` = its start, so a background
check holding an older cursor sees it then.

### `POST /JellyMaktep/Notifications/Read`

```json
{ "Ids": ["52b90f683a2844169b42ed16a803ac13", "e76e420f4e1146cbba95d8fa7c7e03f7"] }
{ "All": true }
```

Marks the given notification or message ids read (unknown ids are ignored), or everything in the feed
with `All: true`. `200` `{ "UnreadCount": 0 }`.

Dismissing a popup or banner message = marking its id read: it then shows `Read: true` on every device.

### `GET /JellyMaktep/Notifications/Prefs` and `PUT /JellyMaktep/Notifications/Prefs`

```json
{ "NewMedia": false }
```

`NewMedia`: "new in the library" notifications, **off by default**. `PUT` takes the same body and returns
the stored value.

## Send (JellyBot)

### `POST /JellyMaktep/Notifications/{userId}`  (admin token or API key: `RequiresElevation`)

```json
{
  "Type": "jellybot.ready",
  "ItemId": "67db7cddba89bde4c1472437a810663a",
  "SeriesId": "…",
  "Name": "The Office",
  "Kind": "NewEpisodes",
  "SeasonNumber": 2,
  "EpisodeNumbers": [3, 4],
  "Count": 2
}
```

- `Type` is required: a dotted lower-case name (`^[a-z0-9]+(\.[a-z0-9]+)*$`, at most 64 chars), not
  `message`. Use `jellybot.ready`.
- All other fields are optional. Send `ItemId`, and `SeriesId` for episodes: they are the title key.
- Limits: `Name` 200 chars, `Kind` 32 chars, `EpisodeNumbers` 500 entries, `BookUnits` 500 labels of 1 to 32 chars.
- `200` `{ "Sent": true }`; `{ "Sent": false }` when dropped by the rule below. `400` bad body, `404`
  unknown user, `401`/`403` without an admin token or API key.
- The plugin missing gives `404` on this route: JellyBot keeps its own storage then.

**One notification per title.** The title key is `SeriesId`, else `ItemId` (else `UserId`, for friend notifications). When a notification with the
same key arrived for the user less than 24 h ago:

| Already there | New one | Result |
|---|---|---|
| `library.new` | `jellybot.ready` | ready replaces it (new id, unread, newest) |
| `jellybot.ready` | `library.new` | new one dropped (`Sent: false`) |
| `jellybot.ready` | `jellybot.ready` | replaces it |
| `library.new` | `library.new` | replaces it; for `NewEpisodes`, `Count` adds up and `EpisodeNumbers` merge (same season), and so do `BookUnits` for `NewBooks` |

## Admin messages (admin token: `RequiresElevation`)

### ServerMessage

```json
{
  "Id": "e76e420f4e1146cbba95d8fa7c7e03f7",
  "Title": "Maintenance",
  "Body": "Tonight **22:00**",
  "Color": "white",
  "Delivery": "popup",
  "ActionLabel": "Read more",
  "ActionUrl": "https://example.com/",
  "ItemId": null,
  "StartUtc": "2026-12-16T20:00:00Z",
  "EndUtc": "2026-12-17T08:00:00Z",
  "Audience": "users",
  "TargetUserIds": ["4f7c…"],
  "CreatedUtc": "2026-12-16T10:25:26.05949Z",
  "CreatedByUserId": "…"
}
```

`Audience`: `all`, `users` (only `TargetUserIds`), `admins`. Bad values fall back to defaults (`white`,
`inbox`, `all`); a non-http(s) link and a label without link are dropped; title max 120, body max 2000.
Up to 50 messages are kept; ended ones are deleted on the next save.

`Delivery`: `inbox`, `popup` or `banner`. One button: when `ItemId` (a Jellyfin item id) is set, `ActionUrl` is
dropped on save and `ActionLabel` is optional (the app has its own default); without it, the
`ActionLabel` + `ActionUrl` pair rule applies. In the feed, `ItemId` is sent only to callers who can see that
item, checked in-process per message on the server.

| Method | Route | Body | Response |
|---|---|---|---|
| GET | `/JellyMaktep/Admin/Messages` | | `{ "Items": [ServerMessage] }` in display order, scheduled and expired included; with `ItemId`, also `ItemName` (omitted when the item no longer exists) |
| POST | `/JellyMaktep/Admin/Messages` | ServerMessage (no `Id`, or an empty one, creates; an existing `Id` replaces in place) | `200` the saved ServerMessage; `400` when title and body are both empty |
| POST | `/JellyMaktep/Admin/Messages/Order` | `{ "Ids": [...] }` | `204`; ids left out keep their order after the given ones |
| DELETE | `/JellyMaktep/Admin/Messages/{id}` | | `204`, or `404` |
| POST | `/JellyMaktep/Admin/Broadcast` | `{ "Message": "text" }` | `200` the saved ServerMessage: a `popup` message to `all`, body only |

The dashboard page (Dashboard → Plugins → JellyMaktep) edits these.

## Live signal (Jellyfin websocket)

When a user gets a notification, or a message becomes active for them (saved or broadcast while active,
or its start time passes; checked every 30 s), the plugin sends this to **every open websocket session of
that user** via Jellyfin's `ISessionManager.SendMessageToUserSessions`:

```json
{
  "MessageType": "GeneralCommand",
  "MessageId": "e041bee03447412e89e25bf27b5ea54b",
  "Data": {
    "Name": "JellyMaktepNotifications",
    "Arguments": { "Reason": "Notification" }
  }
}
```

- `Reason` is `Notification` or `Message`. It is a hint only: on any `JellyMaktepNotifications` command the
  app pulls `GET /JellyMaktep/Notifications?after=<cursor>` and shows new popup messages.
- `Name` is not a value of Jellyfin's `GeneralCommandType` enum: generated clients must read `Data.Name`
  as a string (Fladder's swagger enum maps it to its unknown value), and other clients ignore it.
- Socket: `ws(s)://<server>/socket?ApiKey=<token>` (Jellyfin 12 does not take `api_key` there). Answer
  Jellyfin's `ForceKeepAlive` with `{"MessageType":"KeepAlive"}` every `Data/2` seconds, or the server
  closes the socket after its timeout and signals are lost.
- Nothing is queued: a closed app learns through its next background feed call.

## Storage

`<config>/plugins/configurations/JellyMaktep/notifications/<userId>.json` (notifications, read message ids,
`NewMedia`) and `notifications/messages/messages.json`, written atomically.

## New in the library

The plugin watches Jellyfin's item-added events (ignored for 5 min after server start), groups them per
movie or series, and flushes a group after 60 s quiet (5 min at most). Each user with `NewMedia` on gets
one `library.new` per title they can access (`Kind` `Movie`, or `NewEpisodes` with `SeriesId`,
`SeasonNumber`, `EpisodeNumbers`, `Count`), or one `Summary` when more than 5 titles reach them at once.
