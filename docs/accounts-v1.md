# Accounts, households and shared documents - contract

Status: specified 2026-12-26 (PLAN.md D21 to D23, owner approval in owner-questions Q-10); being built (CM-091..096, INV-093..095). Built by CM-091: `/providers`, sign-in with the test provider, `/signout`, `/me` without `DELETE`, creating, reading and renaming a party, rules 1 to 6; by CM-092: members, roles and invitations; by CM-093: documents, and the rules for lists and stores under "Forwarded calls"; by CM-094: the inventory per party, and deleting a party and an account; by CM-095: real providers (what to enter at each: [sign-in-providers.md](sign-in-providers.md)); by CM-115: plans; by CM-134: kinds of parties, staff and the second app; by CM-139: limits, the free photos of an owner, and the headers; by CM-140: taking one's data away; by CM-141: deleting what is in lists and stores, closing those without a party, the limit on pictures, and the rule for names; by CM-143: leaving no trace of deleted names in the accounts database. Change only through a backlog task. Errors, JSON and time formats are those of [api-v2.md](api-v2.md); every problem document here also has a stable `code`. Besides the codes named below: `400` (`invalid`, with an `errors` map), `404` (`not_found`), `413` (`too_large`, bodies over 16 KB), `429` (`rate_limited`, with `Retry-After`). The codes of the limits are under "Limits". Names: see "Names". Answers carry `Cache-Control: no-store`.

Accounts live in the gateway: it signs people in, keeps the session, knows who belongs where, and forwards calls to the services behind it. The services never see a session and the browser never sees a service key.

With `Accounts:Enabled=false` (the default) nothing on this page exists and the gateway behaves as before.

## Words

- **Account**: one person, known by provider and the provider's subject. For an OpenID Connect provider "provider" is the issuer in its ID token, not the name it has in our configuration. We store that pair and a display name. The first display name is the provider's `name`, cut to 60 characters; `New member` when there is none or when it holds an `@`. Later changes at the provider are not taken over. No password, no e-mail address, no provider token. Two providers are two accounts; they are never joined because an e-mail address matches.
- **Party**: a household or a business (its **kind**). An individual is a party of one. A person can belong to several, of either kind.
- **Role**: what a person is in a party: `owner`, `member` or, only in a business, `staff`. See "Businesses and staff".
- **Document**: a list or a store of Checkme.API, registered to one party.
- **Plan**: what a party may use of what the installation pays for, such as photo recognition with the installation's key: `free`, `paid` or `unlimited`. See "Plans".

## Types

```
Me         { id: guid, displayName: string(1..60), parties: [{ id, name, kind, role }] }
Party      { id: guid, name: string(1..60), kind, plan, members: [{ accountId, displayName, role }] }
kind       "household" | "business"
role       "owner" | "member" | "staff"                          // "staff" only in a business
plan       "free" | "paid" | "unlimited"
Invitation { id: guid, role: "member" | "staff", expiresAt: time, usesLeft: int }   // the token is shown once, when created
Document   { id: guid, kind: "list" | "store", name: string(1..100), access: "members" | "link", feedsInventory: bool, ended: bool }
Export     { id: guid, status: "running" | "ready" | "failed", startedAt: time, finishedAt?: time, expiresAt?: time, bytes?: long }   // bytes only when ready
ExportSize { lists: int, stores: int, pictures: int, bytes: long }
```

### Names

The name of a person, a party and a document is trimmed, then has at least one and at most as many characters as said above. It has no line breaks or other control characters (tabs too, and U+2028 and U+2029), and none of the characters that turn the direction of writing (U+061C, U+200E, U+200F, U+202A to U+202E, U+2066 to U+2069): others read these names, in an invitation for example, and a name must not be able to look like something else or like more than a name. Anything else, such as Hebrew, Arabic or an emoji, is fine. Refused with `400` (`invalid`). In the name a provider gives, line breaks become spaces and the other characters are left out. A name from before this rule stays until it is changed.

The names of items, sections and stores inside Checkme.API do not follow this rule: only those who can open the list or store see them, and an old app that sends one after hours offline would lose what it did.

## Endpoints

Base path `/accounts/v1`. All but the first five need a session: `401` (`signed_out`). A party the caller does not belong to is a `404`, never a `403`. A member or staff doing an owner's work: `403` (`owner_only`). Staff doing what is for owners and members: `403` (`owner_or_member_only`). In the table "member" means an owner or a member, and "anyone in it" staff too.

| Call | Who | Result |
| --- | --- | --- |
| `GET /providers` | anyone | `200 [{ name, displayName }]`, those that are configured |
| `GET /signin/{provider}?returnUrl=` | anyone | Redirect to the provider and back. `returnUrl` is a path on this origin, anything else (also with a backslash or a control character) is replaced by `/`. It is part of an address and so ends up in logs: never put an invitation token in it. An unknown provider: `404`. Back at `returnUrl` the person is signed in, or the address has one more query parameter (before the `#`): `signin=cancelled` when the person or the provider said no, `signin=failed` for everything else, such as a provider that cannot be reached or a limit on sign-ins ("Limits"). The app shows a text for it and removes it from the address. A session the browser had goes on in both cases. |
| `GET /signin/{provider}/callback` | the provider | Where a real provider sends the browser back to; this address is registered there. Redirects to `returnUrl` as above; without a valid `state` begun in the same browser within 15 minutes: to `/?signin=failed`. |
| `POST /signin/test` form `name`, `returnUrl` | anyone | Only with test sign-in: `GET /signin/test` is a page with this form, because a name in an address would end up in logs. `303` to `returnUrl`; the same name is the same account. |
| `POST /signout` body `{ everywhere?: bool }` | anyone | `204`; `everywhere` ends every session of the account |
| `GET /me`, `PATCH /me { displayName }` | account | `200 Me` |
| `DELETE /me` | account | `204`. Deletes the account and its memberships. `409` (`last_owner`) while it is the only owner of a party with other members; parties of which it is the only member are deleted with it, as with `DELETE /parties/{p}`. Every session of the account ends and the invitations it made are withdrawn. Signing in again makes a new account. Two things are remembered for a while, without a name and without the account: see "What is remembered of a person". |
| `GET /me/record` | account | `200`, a JSON file with everything the gateway keeps of this person. "Your data" |
| `POST /parties { id?, name, kind? }` | account | `201 Party`, caller is owner; `household` when there is no `kind`. The same `id` again by an owner of that party: `200` with the party as it is now, its name and kind unchanged. An `id` in use by a party the caller does not own, or of a deleted party: `409` (`party_exists`). `409` (`too_many_parties`) and `429` (`too_many_new_parties`): "Limits". |
| `GET /parties/{p}` | anyone in it | `200 Party` |
| `PATCH /parties/{p} { name?, kind? }` | owner | `200 Party`; what is absent stays, `400` when both are. `409` (`has_staff`) when a business with staff is to become a household; then the name stays too. A business that becomes a household has its open invitations for staff withdrawn. |
| `DELETE /parties/{p}` | owner | `204`. For good: ends every document (we keep its ID, not its name), withdraws the invitations, and deletes the party's inventory and everything in its lists and stores, with the pictures, also of those that had ended before. Nobody can open any of it from then on; it is deleted as soon as calls that were under way have ended and the service that has it can be reached ("What InventoryService gets", "What Checkme.API gets"). What is removed when: "Deleted means". |
| `PATCH /parties/{p}/members/{a} { role }` | owner | `200 Party`; `409` (`last_owner`) when the party would be left without an owner; `409` (`not_a_business`) for `staff` in a household; `409` (`too_many_parties`) when someone is to become an owner who owns as many as one may. When someone becomes staff, the open invitations with the role `member` are withdrawn, because they may know the token of one: they could leave and come back as a member. |
| `DELETE /parties/{p}/members/{a}` | owner, or anyone in it for themselves | `204`; `409` (`last_owner`), also when the owner is the only member. When an owner removes someone else, all open invitations of the party are withdrawn, because the one removed may know a token. |
| `POST /parties/{p}/invitations`, body `{ role? }` or none | owner | `201 Invitation` plus `token`: 7 days, 20 uses. The role is `member` (also without a body) or `staff`; nobody is invited as an owner (`400`). `409` (`not_a_business`) for `staff` in a household. |
| `GET /parties/{p}/invitations`, `DELETE .../{id}` | owner | `200 Invitation[]`, open ones only; `204`, withdraws one, `404` when it is not open |
| `POST /invitations/look { token }` | account | `200 { partyName, partyKind, role, invitedBy }`, `role` being what the caller would become; `404` (`invitation_invalid`) when unknown, used up, expired or withdrawn, without saying which |
| `POST /invitations/accept { token }` | account | `200 Party`, the caller has the invitation's role; already in the party, with whatever role: `200`, the role stays, no use counted, also when the invitation is used up by now (a repeated request); else `404` (`invitation_invalid`) as above |
| `GET /parties/{p}/documents` | member | `200 Document[]`, the oldest first, ended ones included |
| `PUT /parties/{p}/documents/{id} { kind, name, access, feedsInventory }` | member | `201 Document`, or `200 Document` when the party has it already; repeatable. `409` (`other_party`) when another party has the document, ended or not. `feedsInventory` is for lists only: required there, absent or `false` for a store. The `kind` never changes (`400`). An ended document stays ended and unchanged: `200` with `ended: true`. `409` (`too_many_documents`): "Limits". |
| `DELETE /parties/{p}/documents/{id}` | member | `204`; `ended`: nobody can open it any more, also not by link. What is in it is kept until the party is deleted. Repeatable; `404` when the party has no such document. |
| `GET /parties/{p}/export/size` | owner | `200 ExportSize`: about how large the file would be that `POST .../export` makes. `503` (`export_unavailable`), with `Retry-After`, when a service behind the gateway does not answer now. |
| `POST /parties/{p}/export` | owner | `202 Export`: begins to put together everything the party has, in the background. While one is being made: `202` with that one, and nothing new begins. A finished or failed one is replaced and its file deleted at once. |
| `GET /parties/{p}/export` | owner | `200 Export`, the party's one; `404` when there is none (any more) |
| `GET /parties/{p}/export/file` | owner | `200`, the ZIP file as a download, also in parts (`Range`); `404` unless there is one that is `ready` |
| `DELETE /parties/{p}/export` | owner | `204`: stops it, or deletes the file. Repeatable. |

Tokens travel in a body, never in a path or a query, so they are in no log. The app's link is `<origin>/#/join/{token}`, that of the second app `<origin>/business/#/join/{token}`. Either app can use a token of the other.

## Businesses and staff

- Every party has a kind. Parties from before there were kinds, and those made without one, are households. An owner changes it at any time in both directions, except that a business with staff cannot become a household: first remove them or give them another role. Nothing else depends on the kind: documents, plan and inventory stay as they are.
- Staff are people who work in a business and see only what their work needs. They reach the party (its name, kind and plan, and who is in it), its inventory as far as InventoryService lets them, and leaving. Of its lists, stores and invitations they reach nothing: under `/accounts/v1` that is a `403`, and a list or store with `access: members` is a `404` for them as for a stranger. One shared by link is open to them as to anyone who has the ID.
- What staff may do in the inventory is decided by InventoryService, from `X-Member-Role: staff`. A version that does not know this role would take staff for members and show them prices. Therefore the gateway refuses every inventory call of staff, `403` (`owner_or_member_only`), until the operator says with `Accounts:StaffInventory=true` that InventoryService knows it.
- Staff are never the owner a party needs: an owner is the last one, however many staff there are.

## The second app

The client may hold a second app, the portal for businesses, in the folder `business/` of the built client. The gateway serves it at `/business/` as it serves the first one at `/`: `/business` leads to `/business/`, any address below it that is no file gets the second app's page, files under `/business/assets/` are cached for good and everything else is asked for again each time. Both apps are one origin, so they share the session and everything on this page. A client without that folder has one app only, and `/business/` is an address of the first like any other.

## Forwarded calls

| Path | Rule |
| --- | --- |
| `/api/v2/lists/{id}/**`, `/api/v2/stores/{id}/**` | `access: members`: a session of an owner or a member, not staff, else `401` (`signed_out`) or `404`. `access: link`: anyone who has the ID, as today; no account needed. Ended, or registered as the other kind: `404`. Not registered (made before accounts): anyone who has the ID, as today; with `Accounts:CloseUnregistered=true` a `404` for everybody. `PUT .../pictures/{pictureId}` may also be `409` (`pictures_full`) or `502` (`service_unavailable`): "Limits". |
| `POST /api/v2/lists`, `POST /api/v2/stores` | A session, and an `id` already registered to a party of which the caller is an owner or a member, as this kind and not ended; else `401` or `403` (`not_registered`). Only `id` and `name` of the body are forwarded; `400` and `413` as above. |
| Any other path under `/api/v2` | `404`; so is a path in an unusual form (doubled or encoded slashes). |
| `/parties/{p}/inventory/**` | Anyone in the party, else `401` (`signed_out`) or `404`; staff only with `Accounts:StaffInventory=true`, else `403` (`owner_or_member_only`). The prefix is removed; the gateway adds the service key, `X-Party-Id`, `X-Party-Plan` (`free`, `paid`, `unlimited`, or `none`: "The free photos of an owner"), `X-Member-Id` (the account) and `X-Member-Role` (`owner`, `member` or `staff`). What follows the prefix begins with `/api/`, and each part has only letters, digits, `-`, `_` and `.`; anything else is a `404`. |
| `/inventory/**` | `404` with accounts on, whatever else is configured for InventoryService in `ReverseProxy`. |

- The gateway removes `X-Api-Key`, `X-Party-Id`, `X-Party-Plan`, `X-Member-Id` and `X-Member-Role` from every incoming request before it adds its own, and never forwards the session cookie.
- A changing call that a session opens (`access: members`, creating, and the inventory) needs the `Origin` of rule 2: `403` (`bad_origin`). One to a list or store shared by link uses no session and needs none.
- `/api/internal/**` of InventoryService and of Checkme.API is never forwarded, with accounts on or off.
- **A public installation switches `Accounts:CloseUnregistered` on.** A list or store without a party has no owner, counts towards no party's limit, and nobody can have it deleted. The setting is off by default, because an installation that had lists before it had accounts would lose sight of them. It deletes nothing: a member who has the ID can still register such a list for their party, and then it is open again. With accounts off it does nothing.
- An open event stream of a document whose access changed may live on until it reconnects: it carries version numbers only, and the read that follows is checked.

## Plans

- A party has the plan the operator chose for it. As long as none was chosen it has the one `Accounts:DefaultPlan` names, `free` when that is not set; so new parties and those from before there were plans have that one, and a change of the setting reaches all of them. Any other word there: the gateway does not start.
- Everyone in the party reads the plan with the party. No call changes it: a `plan` in a body is ignored like any other unknown field, for owners too.
- The operator lists the parties and changes the plan of one with a command on the machine, `Checkme.Gateway plans` ([local-stack.md](local-stack.md), "Plans"). A change counts from the next call on.
- The gateway only says which plan it is. What a plan allows is decided by the services behind it. There are no prices and no payments.

## The free photos of an owner

The free photos are for a person, not for a household: otherwise whoever makes ten households would have ten times as many.

- Every owner has their free photos in **one** party with the plan `free` in a calendar month (UTC): of the free ones they own, the one they came into first.
- The choice is settled by the first changing call to the inventory of one of their free parties in that month and then stays until the month is over, also when that party is deleted, gets another plan or another owner. Reading settles nothing.
- For a free party that is the choice of at least one of its present owners the gateway sends `X-Party-Plan: free`; for every other free party `X-Party-Plan: none`. Two people who own two households together have free photos in both, each their own.
- `none` is not a plan of a party: `Party.plan` stays `free`, and the operator cannot choose it. Parties with `paid` or `unlimited` are not touched by any of this and use up nobody's choice.
- The services know nothing of accounts or owners. RecognitionService only needs a plan `none` without photos, `Recognition:Included:Plans:none=0`; `scripts/stack.sh` and the phone's script set it. **Without that line it takes `none` for a word it does not know and gives its default plan.** A party on `none` can still use a key of its own.

## Limits

Under `Accounts:Limits`. Each is a whole number of 1 or more (`PictureBytesPerParty` up to 9223372036854775807, the others up to 2147483647), or the word `unlimited`; anything else stops the start.

| Setting | Default at a public address | What is counted | Beyond it |
| --- | --- | --- | --- |
| `PartiesPerOwner` | 10 | parties one account owns | `409` (`too_many_parties`), for making one and for being made an owner |
| `NewPartiesPerDay` | 5 | parties one person made in the last 24 hours, deleted ones too | `429` (`too_many_new_parties`) with `Retry-After` |
| `DocumentsPerParty` | 1000 | lists and stores of a party, ended ones too, because their contents are still stored | `409` (`too_many_documents`) for a new one |
| `PictureBytesPerParty` | 524288000 (500 MiB) | bytes of the pictures in all lists of a party, those of ended lists too, because they are still stored | `409` (`pictures_full`) for a new one, also from someone who has a list by link. Checkme.API's limit for a single list (`Pictures:MaxBytesPerList`) holds as well. |
| `SignInsPerHour` | 100 | sign-ins from one address | `429` (`rate_limited`) with `Retry-After` at the test provider; back to the app with `signin=failed` at a real one |
| `NewAccountsPerHour` | 20 | sign-ins from one address that would make an account | the same; whoever has an account still gets in |

- The defaults hold only when `Accounts:PublicOrigin` is a public address (rule 4) and `Accounts:DefaultPlan` is not `unlimited`. Everywhere else there is no limit but one that is configured. A configured one always counts.
- What exists stays when a limit is lowered. A repeated request for something that exists is answered as before.
- For the limit on pictures the gateway asks Checkme.API before it forwards a picture how much there is; when it gets no answer the picture is refused with `502` (`service_unavailable`), and the app sends it again later. An upload that does not say how long it is counts as 1 MB. That answer to `pictures_full` also has `reason: "pictures_full"`, as Checkme.API's own for a single list. Several pictures sent at the same moment can go beyond the limit by their own size (at most 1 MB each). The limit needs `Accounts:CheckmeApiKey`; the gateway does not start with one and without the other.
- The two limits per hour are kept in memory: no address is stored or logged, and a restart begins anew. The hour begins with the first sign-in from that address.
- An address is an IPv4 address or, for IPv6, the first 64 bits, because one connection has all addresses that begin with them. A phone network or an office can be one IPv4 address for many people; that is why these two are generous.

**What is remembered of a person.** For the free photos and the parties of a day to survive the deletion of an account, the gateway keeps a SHA-256 hash of provider and subject: with the ID of the party that has the free photos until the month is over, and with the IDs and times of parties made for 24 hours. Rows past their time are deleted at the next sign-in of anybody. A hash can be recomputed by whoever knows the subject, so this is still personal data, and a privacy notice must mention it.

## Your data

An owner takes away everything a party has, as one ZIP file, and everybody what is kept of themselves.

**A party.** The app shows `export/size`, starts the export, asks for `export` now and then until it is `ready`, and offers the file.

- Every owner may do each of these calls, whoever began. Members and staff get `403` (`owner_only`). Whoever is an owner no longer cannot get the file either.
- **One at a time:** a party has one export at most, and the gateway makes one after the other, those of other parties too, the one that has waited longest first. One that waits is `running` as well. One that a restart of the gateway interrupted is begun again.
- It is kept for 24 hours after it was finished (`expiresAt`). From that moment on it is a `404`; the file is deleted within a minute or so. A failed one is forgotten after the same time. When the party is deleted, its export goes with it, also one that is being made.
- `failed` means that a service could not be reached several times in a row, or that the disk is nearly full. There is never a file with something missing for such a reason. Starting it again is all one can do.
- The size is an estimate. All of a small party is looked at. Of a large one the first 50 lists and stores, 20 pictures, 20 items with their movements and prices and 20 receipts are, and the rest is taken to be like them; `pictures` is then an estimate too.
- It is no picture of one moment: what is changed while it is being made may be in it or not.

What is in the file:

| Path | Content |
| --- | --- |
| `README.txt` | What this is, when it was made, what is not in it (English) |
| `party.json` | Name, kind, plan, when it was made, and its members with name, role and since when |
| `documents.json` | The lists and stores with their settings, and the file each is in |
| `lists/001 Weekly.json`, `lists/001 Weekly/001 Milk.jpg` | Each list with its items, and their pictures; an item names its picture in `pictureFile` |
| `lists.csv` | The items of all lists |
| `stores/002 Corner shop.json`, `stores.csv` | Each store with sections, map and places; the places of all stores |
| `inventory/*.json`, `inventory/*.csv` | With an inventory: `items`, `movements`, `prices`, `places`, `types`, `intake`, `recipes`, `batches`, `sales`, `receipts`, `consumption`, `reorders`; the JSON has every field, the CSV one row for each record or each of its lines |

- CSV files are UTF-8 with a byte order mark, separated by commas; the first line has the names of the JSON fields. A text that begins with `=`, `+`, `-`, `@`, a tab or a line break has a `'` before it, because a spreadsheet would run it as a formula, and somebody else may have written it.
- **Not in it:** the IDs of lists and stores, because the ID of one shared by link, or of one that was, is what opens it; invitations; session and service keys; keys, settings, usage and photos of photo recognition (photos are kept nowhere); what was in lists and stores that have ended: they are named, but nobody can open them any more.
- The file lies in a folder that only the gateway's user can read, `Accounts:Exports:Folder`, by default beside the accounts database, and is in no backup of `scripts/stack.sh`. An export stops and fails when less than `Accounts:Exports:KeepFreeBytes` (1 GiB) would stay free on that disk.
- Reading for an export counts towards nobody's rate limit at Checkme.API; reading for the size counts for the address that asks.

**A person.** `GET /me/record` has the account (ID, provider, subject, display name, since when), its sessions (from when until when), the parties it is in with role and since when, the invitations it made that are still kept, and what is remembered of the person ("Limits"). The tokens of sessions and invitations are not in it, nor their hashes. What a person wrote in a party belongs to the party.

## Headers

Every answer of the gateway, also of the forwarded services and with accounts off, has these, unless the answer brings its own:

| Header | Value |
| --- | --- |
| `Content-Security-Policy` | Only what this origin serves: scripts (and WebAssembly, for reading barcodes), styles (also inline, for the component library), fonts, pictures and media (also `blob:`; pictures `data:`), calls, the service worker and the manifest. No frames in either direction, no plugins, no `<base>`, forms only to this origin. With accounts off, calls to other addresses are allowed, because the address of an InventoryService is typed into the app there. |
| `Referrer-Policy` | `same-origin`. Not `no-referrer`: with it browsers send `Origin: null` with a form, and rule 2 would refuse the test sign-in. |
| `Permissions-Policy` | the camera for this origin; no microphone, location, payment or USB |
| `X-Content-Type-Options` | `nosniff` |
| `Strict-Transport-Security` | one year, when the call or `Accounts:PublicOrigin` is https and the host is not this machine itself. Without `includeSubDomains`: other names of the domain are not ours to decide about. |

The policy covers both apps. A client that needs anything from another origin (a font, a script, a map) needs a change here first.

## Rules

1. Session: a cookie, `HttpOnly`, `SameSite=Lax`, `Secure`, `__Host-` prefix, 30 days sliding, checked against the database on every request, so removing a member, another role or `everywhere` works at once. A session in use is extended at most once an hour. Signing in again ends the session this browser had.
2. Every changing call to this origin that uses the session needs an `Origin` header equal to the configured `Accounts:PublicOrigin`; else `403` (`bad_origin`). Under `/accounts/v1` this holds for every changing call, with or without a session, so that no other site can sign a visitor in as someone else.
3. `Accounts:PublicOrigin` must be `https`, except with `Accounts:AllowInsecureHttp=true` (test hosts; the cookie is then without `Secure` and prefix, and a warning is logged at each start).
4. Test sign-in (`Accounts:TestSignIn=true`) offers a provider `test` that takes any name. The gateway refuses to start when it is on together with a real provider or without `AllowInsecureHttp`. It also refuses to start with `TestSignIn` or `AllowInsecureHttp` when `PublicOrigin` is a **public address**: any that is not this machine (`localhost`, 127.0.0.0/8, `::1`), not in a private network (10/8, 172.16/12, 192.168/16, 100.64/10, 169.254/16, `fc00::/7`, `fe80::/10`), and not a name that is used inside one only (without a dot, or ending in `.localhost`, `.local`, `.internal`, `.home.arpa` or `.test`). The name is judged as written; nothing is looked up.
5. Rate limits per address on sign-in and invitation calls, counted together (`429`); an address is what "Limits" says. Behind a proxy, `X-Forwarded-For` and `X-Forwarded-Proto` are believed only when the connection comes from an address in `Gateway:TrustedProxies`; from anyone else they are ignored. A gateway behind a proxy without that setting takes everybody for one address.
6. Accounts, sessions, parties and documents are in a SQLite file of their own. Session and invitation tokens are stored as hashes. Logs hold IDs, never names, tokens or cookies; the gateway's own entries leave out the IDs of documents, because for one shared by link the ID is the secret. The address of a callback holds the provider's one-time code and our `state`; both are worthless without the client secret and the cookies of that browser. A failed sign-in is logged with an error code, never with the provider's text.

7. When `Accounts:PublicOrigin` is a public address (rule 4), the gateway does not start without `Accounts:CheckmeApiKey`: it could not delete what people delete. Elsewhere it logs a warning at each start.

## What Checkme.API gets

The gateway needs the key of Checkme.API (`Access:ApiKey` there) in `Accounts:CheckmeApiKey`. The calls are described in [api-v2.md](api-v2.md), "Internal calls"; the address is that of the cluster `checkme` in `ReverseProxy`.

- **Deleting.** After a party was deleted here, alone or with the account of its last member, the gateway has the contents of all its documents deleted, 50 to a call (all but the last with `more`), once calls that create one of them have ended. What fails is tried again until it has worked, as with InventoryService below, also after a restart. The same is done at the first start with a key for parties deleted before there was one, and for those deleted before CM-141.
- **Size of the pictures**, for the limit above.

Deleted means there that neither the database file nor its log nor the folder of the pictures has it any more. Checkme.API writes its database file anew for that, so names that had been replaced or removed earlier, in any list, leave no trace after it either; until the next such deletion, unused parts of the file can still hold some. Not reached: backups made before (they go when newer ones replace them).

## What InventoryService gets

With `Parties:Folder` set it serves many parties, each with a database file of its own, chosen by `X-Party-Id`. Without it, it is the single installation it is today. The gateway needs its key in `Accounts:InventoryApiKey`; without one the installation has no inventory: `/parties/{p}/inventory/**` is a `404` and nothing below is sent. The address is that of the cluster `inventory` in `ReverseProxy`. The plan of a party comes with each forwarded call only (`X-Party-Plan`), not with the internal calls below.

| Internal call (service key) | Result |
| --- | --- |
| `PUT /api/internal/parties/{p}/intake-lists { listIds }` | `204`; the lists whose ticked items feed this party's intake (`feedsInventory`, not ended), the oldest first, because reorders go to the first one. The gateway sends it whenever `feedsInventory` or a document changes, and for all parties at its start. |
| `DELETE /api/internal/parties/{p}` | `204`, also when there was none; deletes the party's file. Sent after the party was deleted here, and again at a start until it was confirmed. |

Any other answer, or none, is tried again until InventoryService has it: after a second, then less and less often, at least once a minute. The person does not wait for it.

## Deleted means

After a party, an account or a member was deleted, no name that went with it can be read in the files any more: not in rows, not in unused parts of the file, not in the log.

| Where | What goes | When |
| --- | --- | --- |
| Accounts database, rows | With a party: its name, its members, invitations and export, and the names of its documents. With an account: its name, provider and subject (which can be an e-mail address), its sessions and memberships, the invitations it made, and the parties it was alone in. With a member: the membership and, when somebody else removed them, the party's invitations; their name belongs to their account and stays with it. | In the transaction of the call, before the `204` |
| Accounts database, traces: `accounts.db`, `-wal`, `-shm` | Whatever SQLite left behind of these, also of names they had before | Right after the call, usually within a second. The gateway writes the file anew (`VACUUM`) and empties the log, once for each deletion, or once for several that came close together. |
| Checkme.API | What was in the party's lists and stores, with traces and pictures | "What Checkme.API gets" |
| InventoryService | The party's file | "What InventoryService gets" |

- The call does not wait for the traces and does not fail because of them. While somebody reads the database all the time, such as a backup, or the disk is full, it is tried again: after a second, then less and less often, at least once a minute, and after a restart. What is still to do is noted in the database, in the transaction of the deletion. Other calls that write wait for the moment the file is being written; reading goes on.
- Until the other services have confirmed, and after it, the gateway keeps of a deleted party: its ID, when it was deleted and who has confirmed; and the ID, kind, settings and age of its documents, so that they stay closed. No names. What the limits remember is a hash ("What is remembered of a person"). A confirmation deletes no name, so nothing is written anew for it.
- A name that is only changed, an ended document and a withdrawn or expired invitation do not cause this. What they replace or delete is overwritten in the file, but it can stay in the log for a while, and single traces in unused parts, until the next deletion of a party, an account or a member. The name of an ended document is kept until its party goes.
- The first start with this version (CM-143) does it once, for what was deleted before.
- Not reached: backups made before; they go when newer ones replace them.

Not covered yet: what RecognitionService keeps of a party (its key, choices and usage) stays there when the party is deleted. Only InventoryService can reach that service, and it does not pass the deletion on.
