# jellymaktep
JellyMaktep: Jellyfin 12 plugin for Cine Maktep (personal reviews, notification bus, later friends and settings sync)

## Install

In Jellyfin (12.1 or later): Dashboard → Plugins → Repositories → add

```text
https://raw.githubusercontent.com/irican-f/jellymaktep/main/manifest.json
```

then install **JellyMaktep** from the catalog and restart the server.

## API

Every endpoint needs a Jellyfin token and only ever acts on the calling user's own reviews.

| Method | Route | |
|---|---|---|
| GET | `/JellyMaktep/Reviews/{itemId}` | my review, or 404 |
| PUT | `/JellyMaktep/Reviews/{itemId}` | body `{score: 1-10, comment?: ≤ 2000 chars}`; movies and series only |
| DELETE | `/JellyMaktep/Reviews/{itemId}` | 204, or 404 |
| GET | `/JellyMaktep/Reviews?order=recent\|score&startIndex&limit` | my reviews, paged, with `TotalCount` |
| GET | `/JellyMaktep/Reviews/Ids` | `[{ItemId, Score}]` by score then title |
| GET | `/JellyMaktep/Items?…&reviewFilter=rated\|unrated&sortBy=MyScore` | Jellyfin's `/Items` for the caller (same parameters and `BaseItemDtoQueryResult`), plus my-review filter and sort, paged server-side |

Reviews live in `<config>/plugins/configurations/JellyMaktep/reviews/<userId>.json`, keyed by the
title's TMDB id (else IMDb id, else item id), so they survive a file replacement. Saving also sets
the user's Jellyfin `Rating` to the score (Jellyfin derives `Likes` from it: true from 7); deleting
clears it. The comment never leaves the plugin.

## Notifications

One feed per user (server messages, JellyBot "ready", new titles), with read state on the server and a
live signal over Jellyfin's websocket. Admin messages are written in Dashboard → Plugins → JellyMaktep.
Contract: [docs/notifications-api.md](docs/notifications-api.md). Ported from
[Moonbase](https://github.com/Moonfin-Client/Plugin) (GPL-3).

## Build

```sh
dotnet test tests/JellyMaktep.Tests/JellyMaktep.Tests.csproj
dotnet publish src/JellyMaktep/JellyMaktep.csproj -c Release -o publish
```

Release: bump `<JellyMaktepVersion>` in the csproj, then push a tag `v<version>`. The Release
workflow builds the zip, creates the GitHub release and adds the version to `manifest.json`.
