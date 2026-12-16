# JellyMaktep library lookup: API contract

Tells which titles of an outside list (Letterboxd, IMDb, TMDB, streaming charts) are on the server for the
caller, in one call per row. Verified live on Jellyfin 12.1.

Conventions as in [notifications-api.md](notifications-api.md): Jellyfin token, PascalCase, null properties
omitted, Guids as 32 lower-case hex digits, request bodies read case-insensitively.

## `POST /JellyMaktep/Library/Lookup`

```json
{
  "Items": [
    { "Tmdb": "65", "Imdb": "tt0298203", "Type": "Movie" },
    { "Tvdb": "273005", "Type": "Series" },
    { "Tmdb": "99999999" }
  ]
}
```

- `Items`: up to **1000** titles. Each has any of `Tmdb`, `Imdb`, `Tvdb` (strings) and an optional `Type`:
  `Movie` or `Series`. Give the type: a TMDB id is only unique within movies or within series. Without it (or
  with another value) both are searched.
- `200`:

```json
{
  "Items": [
    { "Tmdb": "65", "Imdb": "tt0298203", "ItemId": "4877431f37a31e5e2c4528a37b1686b5" },
    { "Tvdb": "273005", "ItemId": "10829303689bc2df09cdb793eda674cc" },
    { "Tmdb": "99999999" }
  ]
}
```

  Same count and order as the request. Each row echoes the ids it was given (`Tmdb`, `Imdb`, `Tvdb`, omitted
  when not given) and carries `ItemId`, the caller's movie or series, **omitted when the title is absent**.
- `400` over 1000 titles; `401` without a token.

## Rules

- Matched against the movies and series the **caller** can access (library access and parental rating
  applied): a title only in a library the caller cannot open is absent.
- Order of matching per title: TMDB id, then IMDb id, then TVDB id; ids compare case-insensitively and
  trimmed. When two items share an id, the first one the library returns wins.
- Work happens in the plugin in one library query: never put the ids in a URL.
