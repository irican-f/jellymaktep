# JellyBot's settings: API contract

Where JellyBot is, and the access token of the gate in front of it (Pangolin). The app bundles neither: it asks here
once a user is signed in. Conventions as in [notifications-api.md](notifications-api.md).

## `GET /JellyMaktep/JellyBot`

For any signed-in user. An API key alone is nobody: `401`. Always `Cache-Control: no-store`.

```json
{ "Configured": true, "Url": "https://jellybot.example.com", "AccessTokenId": "made-up-id", "AccessToken": "made-up-token" }
```

- `Url`: http(s), no trailing slash, no query. With access tokens: https only.
- `AccessTokenId` and `AccessToken` come together or not at all. The app sends them as `P-Access-Token-Id` and
  `P-Access-Token`, only to the host and scheme of `Url`.
- Not set: `{ "Configured": false }`. The app then shows nothing about JellyBot.
- `404`: a plugin older than this endpoint, or no plugin.

## Live signal

Saving the settings sends the general command `JellyMaktepJellyBot`, without arguments, to every open session. The app
then asks again. The values never travel in the signal.

## Admin (`RequiresElevation`)

- `GET /JellyMaktep/Admin/JellyBot`: `{ "Url": "…", "HasTokens": true }`. Never a token.
- `PUT /JellyMaktep/Admin/JellyBot`: `{ "Url": "…", "AccessTokenId": "…", "AccessToken": "…" }`. A token left out is
  kept, an empty string clears it, an empty `Url` clears everything. `204`, or `400` with a reason that repeats no
  value: a bad address, one of the two without the other, or a character that can not go in a header.

Edited in Dashboard → Plugins → JellyMaktep. Nothing about them is logged.

## Storage

`<config>/plugins/configurations/JellyMaktep/jellybot.json`, written atomically, in clear like Jellyfin's own keys: a
backup of Jellyfin's configuration holds the token. It is not in Jellyfin's plugin configuration, which the dashboard
receives whole.
