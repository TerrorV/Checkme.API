# Is the stack ready for strangers? (CM-139, 2026-12-30)

**No door was found open between households.** Before the address is public the lead has to decide on six points below ("Before the
address is public"); the rest can wait. What was small is fixed in the same commit.

Looked at: Checkme.API `dev` with CM-139 in the working tree, Check-me `9a06fac`, InventoryService `6c2fd1b` and later `4c5872f`,
RecognitionService `29f2a5f`; an instance of the stack of its own on the node (port 18480, `scripts/stack.sh` with a folder of its own,
test sign-in), called with a script over http. Nothing else was called, no photo went to a provider, and the shared stack on port 8480 was
left alone. **Not looked at:** the real address, its TLS and proxy (there is none yet), sign-in with a real provider (tests with a
provider of our own only), the phone, and the services by themselves behind the gateway beyond what is said here.

## What was tried

Five callers: a stranger without a session (a guest with a link is the same caller who knows an ID), somebody of another household, and
staff, a member and an owner of a business. In the tables: `401` not signed in, `404` as if it did not exist, `403` not for this role;
a `400` or `415` comes from the empty body sent, so the caller got through.

| What | Stranger | Other household | Staff | Member | Owner |
| --- | --- | --- | --- | --- | --- |
| A list or store for members: read, changes, events, ops, pictures | 401 | 404 | 404 | yes | yes |
| The same shared by link | yes | yes | yes | yes | yes |
| The same, ended | 404 | 404 | 404 | 404 | 404 |
| Every other route of InventoryService's contract, `/parties/{p}/inventory/api/**` | 401 | 404 | 403 (`StaffInventory` off) | yes | yes |
| Its settings, keys and usage of photo recognition | 401 | 404 | 403 | 403 | yes |
| Its `/api/internal/**`; every route under the old `/inventory/**` | 404 | 404 | 404 | 404 | 404 |
| The party and its members | 401 | 404 | reads | reads | yes |
| Its documents | 401 | 404 | 403 | yes | yes |
| Invitations, roles, removing people, deleting the party | 401 | 404 | 403 | 403 | yes |

The gateway's own routes are also in a test for each role that fails when a route is added without a line in it (`BusinessTests`).

| Tried | Found |
| --- | --- |
| An item of one party asked for in the path of another; registering another party's lists and stores | `404`; `409` for all six |
| Headers a caller may not set: `X-Party-Id`, `X-Party-Plan`, `X-Member-*`, `X-Api-Key`, `X-Original-URL`, `X-HTTP-Method-Override` | No effect |
| `X-Forwarded-For` to get around the limits | No effect from an address that is not in `Gateway:TrustedProxies` (30 calls, then `429`); believed from one that is |
| 39 odd paths: `..`, `%2e%2e`, `%2f`, `%5c`, doubled slashes, other case, `;`, braces around the ID, a whole address as path, `appsettings.json`, `.env` | `401`, `404` or the app's own page. No file outside the client's folder, no way to `/api/internal` |
| Methods HEAD, OPTIONS, TRACE, PROPFIND and an invented one | Same answer for the caller as for GET, or `404`/`405` |
| A signed-in owner's cookie with no `Origin`, `null`, another site, the right host without its port or with another ending | `403` for all six changing calls; reading from another site gets no CORS header |
| `returnUrl` to another site (`//evil`, `/\evil`, `https://evil`) | Goes to `/` |
| Broken bodies: 5,000 nested brackets, empty, `null`, not UTF-8, half a surrogate, wrong types; 20 KB, 300 KB, 2 MB, 20 MB, 40 MB | `400` or `413`, never a `500`; one `502`, see "Fixed" |
| Something that is no picture as a picture | `415` |
| Guessing invitation tokens | `404`, then `429` after 30 a minute |
| Ports of the three services from the network address | Closed; only the gateway answers |
| Names and cookies in the gateway's log | None |
| The free photos: a second and third free household of one owner, with the included key on | 10 photos in the first, `none` and 0 in the others; a photo there is refused (`limit_reached`) before any engine is asked. Deleting the first and making a new household: still 0 |

**In the browser** (Chromium, Check-me's own tests, with the policy):

- `scripts/stack.sh smoke`: 118 passed; 20 skipped, those that need an engine for photos.
- Check-me's `scripts/e2e.sh` with camera, scanner, photo, shelf and pictures: 44 passed, with a fake camera and the fake engine. The barcode
  reader is the WebAssembly one there.
- The same tests and those of accounts and households once more, from a copy in which every page came from the gateway and every violation of the policy
  was written down: 57 passed, 233 pages with the policy, **no violation**. A control with a foreign picture and a foreign call was written down, so
  the listener works.
- Not tried: Safari, Firefox, a real phone, and the second app, which does not exist yet (CM-135).

## Fixed with CM-139

| Found | Now |
| --- | --- |
| Anyone could make any number of households, accounts, lists and stores, and got free photos for each household | Limits by configuration, on by themselves at a public address; free photos for each owner ([accounts-v1.md](../accounts-v1.md), "Limits" and "The free photos of an owner") |
| Test sign-in and plain http could be left on at a public address | The gateway does not start |
| No security headers | On every answer |
| Behind a proxy everybody would have been one address; there was no setting for it | `Gateway:TrustedProxies` |
| Someone with IPv6 has 2^64 addresses, each counted by itself, also in Checkme.API | Counted by the first 64 bits |
| A picture over the limit was a `502` through the gateway, because Checkme.API cut the connection. A client may take that for a server that is down and try again | `413`, with a test |

## Done since, with CM-141

Points 1, 4 and 6 below, as far as Checkme.API is concerned, and the event streams and names of "Can wait": deleting a party or an account
deletes what was in its lists and stores; `Accounts:CloseUnregistered` closes those without a party (**off by default, to be switched on
here**); a party's pictures have a limit, 500 MiB at a public address; 20 event streams for each address and list; names refuse line breaks and
characters that turn the direction of writing. The gateway does not start at a public address without `Accounts:CheckmeApiKey`. Still open of
point 6: the limits in InventoryService and on calls by those who are signed in.

## Before the address is public: for the lead

1. **Contents are never deleted.** Checkme.API has no call to delete a list or store. Ending one, deleting a household or deleting an account only
   closes the door: names of items and pictures stay in the database for good. Someone who deletes their account will expect otherwise, and
   so may the law. Needs an internal delete in Checkme.API that the gateway calls as it does for InventoryService.
2. **RecognitionService keeps a deleted party's key**, choices and usage. It has `DELETE /v1/party`; InventoryService does not pass the deletion
   on. A person's own API key is the most sensitive thing we hold.
3. **What is remembered of a person** after deletion (a hash, for the free photos until the month is over, for new households 24 hours) is
   personal data. Owner: agree, and put it into the privacy notice. Without it, deleting the account and signing in again gives new free photos.
   Backups are the same question: they keep everything until `BACKUP_KEEP` (14) newer ones exist.
4. **Lists and stores from before accounts** are open to anyone with the ID, and whoever registers one first has it: the others with the link are
   then shut out (tried: `201`, then `401` for the guest). Decide on a date after which unregistered ones are closed, or start the public installation with an empty database.
5. **Hosting (CM-053) must**: put `Gateway:TrustedProxies` to the proxy's address, let only the proxy reach the gateway's port, set
   `Recognition:Included:Plans:none=0`, and give the gateway a lasting place for ASP.NET's data-protection keys if it runs in a container (otherwise
   a restart fails every sign-in with a provider that is under way). The gateway warns about none of these. A proxy must not buffer event streams.
6. **Storage and calls are not limited per party** beyond the number of lists. No limit was found in InventoryService on
   items, receipts or movements, and apart from photos neither it nor the gateway limits how often a signed-in person calls; Checkme.API does (300 a minute for each address). A list can hold 50 MB of
   pictures, so 1,000 lists are 50 GB for one household on the plan `free`. A limit in bytes for each party would be the honest one.

## Can wait

| Found | Weight | Suggestion |
| --- | --- | --- |
| Open event streams are not limited: a guest with one link held 279 at once, stopped only by the 300 calls a minute | medium | At most some 20 for each address and list in Checkme.API |
| The app has no words for `too_many_parties`, `too_many_new_parties` and `too_many_documents`; a `429` is told as a short wait, but the one for new households lasts up to a day | medium, Check-me | Texts for the three codes, and `Retry-After` used |
| A free household without photos has `recognition: false` and `recognitionAllowance.plan: "none"`; the app can say that the photos are used up and new ones come next month, which is not so there | medium, Check-me | A sentence of its own: the free photos are in your first household |
| Check-me's `e2e.sh` starts RecognitionService without the plan `none`, which then counts as `free` | low, Check-me | `Recognition__Included__Plans__none=0` and a test |
| One person with accounts at two providers has everything twice, also the free photos | low | Accept; joining accounts by e-mail address is worse |
| Names may hold line breaks and characters that turn the direction of writing, so a household can look like another in an invitation. The app escapes HTML and the operator's command strips control characters | low | Refuse them in accounts-v1.md, "Names" |
| IDs of accounts stay in InventoryService's history after the account is deleted | low | Part of 1 |
| `PUT` of a document tells whether an ID is registered by someone (`409`) | low | Accept: whoever has the ID could open it, or knew it anyway |
| `Server: Kestrel` in every answer; `AllowedHosts` is `*` | low | Set both when hosting |
