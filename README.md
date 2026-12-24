# jellymaktep
JellyMaktep: Jellyfin 12 plugin for Cine Maktep (personal reviews, notification bus, friends, per-user preferences, library lookup)

## Install

In Jellyfin (12.1 or later): Dashboard → Plugins → Repositories → add

```text
https://raw.githubusercontent.com/irican-f/jellymaktep/main/manifest.json
```

then install **JellyMaktep** from the catalog and restart the server.

## API

Every endpoint needs a Jellyfin token and only ever acts on the calling user's own reviews (friends may read them: see below).

| Method | Route | |
|---|---|---|
| GET | `/JellyMaktep/Reviews/{itemId}` | my review, or 404 |
| PUT | `/JellyMaktep/Reviews/{itemId}` | body `{score: 1-10, comment?: ≤ 2000 chars}`; movies and series only |
| DELETE | `/JellyMaktep/Reviews/{itemId}` | 204, or 404 |
| GET | `/JellyMaktep/Reviews?order=recent\|score&startIndex&limit` | my reviews, paged, with `TotalCount` |
| GET | `/JellyMaktep/Reviews/Ids` | `[{ItemId, Score}]` by score then title |
| GET | `/JellyMaktep/Items?…&reviewFilter=rated\|unrated&sortBy=MyScore` | Jellyfin's `/Items` for the caller (same parameters and `BaseItemDtoQueryResult`), plus my-review filter and sort, paged server-side |
| GET | `/JellyMaktep/Items?…&reviewsOf=<userId>&sortBy=TheirScore\|DateRated` | a friend's (or my) rated titles: [docs/friends-api.md](docs/friends-api.md) |

Reviews live in `<config>/plugins/configurations/JellyMaktep/reviews/<userId>.json`, keyed by the
title's TMDB id (else IMDb id, else item id), so they survive a file replacement. Saving also sets
the user's Jellyfin `Rating` to the score (Jellyfin derives `Likes` from it: true from 7); deleting
clears it. The comment never leaves the plugin.

## Friends, preferences, library lookup

- Friends (requests, discreet decline, profiles, a friend's ratings): [docs/friends-api.md](docs/friends-api.md).
- Per-user preferences (hide anime filler per series): [docs/prefs-api.md](docs/prefs-api.md).
- Which titles of an outside list are on the server: [docs/library-lookup-api.md](docs/library-lookup-api.md).

## JellyBot's address

Dashboard → Plugins → JellyMaktep → JellyBot: the address and the access token of the gate in front of it. The app gets
them from here once a user is signed in, and bundles none: [docs/jellybot-api.md](docs/jellybot-api.md).

## Moonbase rating sources

Scheduled task **Moonbase rating sources** (Dashboard → Scheduled tasks → JellyMaktep, every hour, and right
after a user is created): adds MyAnimeList to each user's Moonbase MDBList rating sources when missing
(Moonbase 3.1.1 only finds the server's MDBList key through a user's stored settings). Users who already have
it are skipped. Moonbase missing or Settings Sync off: logged, run stops. Calls Moonbase over HTTP on the local
server with an API key named `JellyMaktep` that the plugin creates once. Moved from JellyBot.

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
