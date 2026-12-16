# JellyMaktep preferences: API contract

Per-user preferences stored on the server, so they follow the user across devices. Always the calling user's
own; never takes a user id. Verified live on Jellyfin 12.1.

Conventions as in [notifications-api.md](notifications-api.md): Jellyfin token, PascalCase, Guids as 32
lower-case hex digits, request bodies read case-insensitively.

## Hide filler ("Masquer les fillers")

Series for which the app hides Filler and Recap episodes (Moonbase's anime markers).

### `GET /JellyMaktep/Prefs/HideFiller`

`200`:

```json
{ "SeriesIds": ["10829303689bc2df09cdb793eda674cc", "e0602d30aa08e4c87634392804a663c8"] }
```

Empty list (`{"SeriesIds": []}`) when none. Order is the order last PUT.

### `PUT /JellyMaktep/Prefs/HideFiller`

```json
{ "SeriesIds": ["10829303689bc2df09cdb793eda674cc"] }
```

Replaces the caller's whole list (toggle a series = GET, add or remove, PUT). Duplicates and the empty Guid
are dropped; ids are not checked against the library. `SeriesIds` missing or null clears the list.

- `204` stored.
- `400` a value that is not a Guid (dashed or 32-hex both accepted), or more than 5000 ids.
- `401` without a token.

## Storage

`<config>/plugins/configurations/JellyMaktep/prefs/<userId>.json`, written atomically.
