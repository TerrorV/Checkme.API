# Platform direction: inventory first, accounts, one shared service

Status: **approved by the owner 2026-12-26** ("yes ii approve"; owner-questions Q-10). Decisions are in PLAN.md D21 to D24;
this page is the background, and its open decision 1 (forecasting, rechecks, batches) is still open. Written 2026-12-25 by the OpenClaw main agent from the owner's messages in the Personal
Inventory topic. Asked under owner-questions Q-10.

## What the owner said

- 2026-12-24 16:50 UTC: "I was thinking this wole thing to be a single platform with the check list just an
  expression of the whole".
- 2026-12-25 04:48 UTC: "In general what i envision is an inventory service for sme or individuals. Too keep tally
  of your warehouse, your basement your cupboards etc. To be able to find things quickly, to know when things run
  out or will run out, to be able to contribute as a member of such party. The checklist initially had the idea to
  be usable offline as well (no registration, all is kept on client device). In that mode you are a single
  person (no easy way to share and/or sync shopping lists)".
- 2026-12-25 04:58 UTC, answering five questions:
  1. Members: "at some point we'll have to provide a login/account and sso like google, fb, okta would be best
     fit."
  2. Solo mode: "The solo (offline) mode would be for simple checklist only. I dont expect stock to be maintained
     in the browser."
  3. Solo to party: "shouldnt really matter. Whats more important is online vs offline mode (if an individual has
     registration then were done). But one using the offline checklist moving to an account... perhaps we can
     just copy their checklist to the new account."
  4. Hosting: "A single service (serving many individuals or SMEs) but if a big brand wants a white label
     interface they can have it. Or if a big brand wants isolated inventory we deploy one for them. Smes and
     individuals cant be bothered with infra."
  5. Forecasting: the message ends at "Run"; answered in the next message.
- 2026-12-25 05:03 UTC: "Run out is the interesting one. Average consumption rates, expiration dates, qr codes of
  locations you can scan (a qr code of an isle in your basement or a cupboard). Scanning barcode of a product or
  sharing a recipie, taking photo of the plot with all products, perhaps even taking picture of your meal
  (instagram integration?) It doesnt give you exact quantity but a rough estimate most of the time so some trends
  can be inferred".
- 2026-12-25 05:04 UTC, on exact amounts against estimates: "For an sme exact items are ok. For individuals nkt"
  (read as "not").
- 2026-12-25 05:08 UTC: "If we can get an exact number for individual then its ok to show it".
- 2026-12-25 05:11 UTC: "For sme id expect that they might have resources and ready products (and when selling say
  3 muffins you can deduct resources) or even when adding ready products into the inventory: a batch of 20
  muffins".
- 2026-12-25 05:14 UTC: "I also would like to have the app to ask when something becomes too uncertain (havent
  been checked for a while, has been used several times, or even at random) but this shouldnt be too invasive:
  prompting single item/location recheck... or even take a pic of your cupboard".
- 2026-12-25 05:16 UTC: "Also for the checklist: having a picture of the item would be helpful feature".
- 2026-12-25 05:29 UTC, after a first run of two photos of one cart: "Id expect several shots to be take when adding
  new items to the cart".
- 2026-12-25 05:34 UTC, on what makes shots one trip: "Timestamp and location can do that?" The main agent
  answered yes for grouping, and the owner approved recording it ("Yes", 05:35 UTC).
- 2026-12-25 10:25 UTC, on how long a gap ends a trip: "Make it 60mins".

## The direction, as read from that

1. The product is an inventory service. The checklist is its shopping and restocking view.
2. Two modes, and the line between them is offline against online, not one person against several:
   - **Offline:** a plain checklist, no registration, everything on the device, no sharing, no stock.
   - **Online:** an account. Stock, places, sharing and everything else need it. An individual is an account
     with a party of one.
3. Sign-in through outside providers (Google, Facebook, Okta named). "At some point": not dated.
4. People contribute to a shared inventory as members of a party (household or business).
5. One service hosts many individuals and businesses. A large brand can have its own look on that service, or
   its own separate installation.
6. Moving from the offline checklist to an account copies the checklist once.

7. "Will run out" is an estimate, not a count. It is inferred from many light signals (average use, expiry
   dates, scans of products and of place codes, recipes, photos of a shelf or of a meal) and shown as a trend.
   Exact stock-taking is not expected of an individual. A business keeps exact counts, as the ledger does
   today. It is not a mode to choose: an amount is shown as exact when it is known and as an estimate when it is
   not, for anyone.
8. A business has resources and ready products. Two ways to work, both wanted: selling a product deducts its
   resources directly (made to order), or making a batch deducts the resources and adds the ready products to
   stock, which a sale then deducts (made for stock).
9. The app asks for a recheck when an amount has become too uncertain: not checked for a while, used several
   times since, or now and then at random. One item or one place at a time, or a photo of the cupboard. It must
   not be intrusive.
10. An item on the checklist can carry a picture.
11. A cart is photographed several times during one shopping trip, as items are added. Each shot adds to what the
    trip already knows; it does not start again. Time and place decide which shots are one trip, without asking
    the user: shots close together in time and in the same place belong together; a gap of 60 minutes or
    leaving the shop starts a new trip; a receipt ends one.

## What it replaces in today's plans

| Today | Under this direction |
| --- | --- |
| PLAN.md scope: "Out of scope: accounts and login" | Accounts and sign-in are in scope. |
| D7: a list ID is a secret link; whoever has it can edit | Online lists belong to a party and are opened by its members. Whether a link still shares a list is open (below). |
| D11: the client holds the InventoryService address and API key | No address or key for the user; access follows the signed-in member. |
| D15, Q-08: one installation per brand, no shared instances, no accounts | One shared service for many parties; a separate installation only for a brand that asks. Brand look on the shared service is new. |
| PLAN.md scope: "file attachments" out; D7: "File upload is removed"; D14: "Photos are not stored" | Item pictures are stored (point 10). Recognition photos can stay unstored. |
| Inventory is an optional section of the checklist | The checklist is a view of the inventory; offline it stands alone. |
| Inventory plan: one configured list feeds intake (`Intake:ListId`, Q-04) | Any list of the party can feed its inventory. |
| D5: one SQLite file per service | To be re-examined for many parties on one service (below). |
| Lists are created on the server | The offline checklist must be creatable and usable with no server at all. |

What carries over unchanged, as far as read: the list and store operations and their offline queue, stock items,
places, movements, units, deductions, reorder thresholds, scanning, recognition with bring your own key, brands
as build-time files, the three languages.

## Not in the code today

Read from the plans and the client, not from a full review of InventoryService.

- No party, no member, no record of who made a change.
- No forecast of when an item will run out; only thresholds on the current amount.
- The checklist needs the server to create a list.
- A recipe only has inputs. It deducts resources through a proposal the user confirms, but it is not tied to a
  product item and never adds anything to stock, so neither "sell 3 muffins" nor "a batch of 20 muffins" exists
  as one step (InventoryService README: "A recipe never changes stock"; proposals of kind `sale`, `recipe`,
  `manual`).

## Open decisions for the owner

1. **Forecasting.** Direction answered (point 7). Still open: what makes an amount "known" (a count, a scan of
   every unit, a purchase with a quantity) and when it stops being known (time passed, an unconfirmed guess); how an estimate and its uncertainty are shown next
   to counted stock (today every amount is exact and never negative), whether an item can be "about half left"
   without a number, expiry dates per item or per purchase, and whether a meal photo or an Instagram link is in
   scope at all (a third-party sign-in and its terms; not examined). Place codes are new: the inventory has
   places but, as far as read, no scannable code for one.
   Products and batches (point 8): whether a product is made to order or for stock is set per product; what a
   batch records (date, expiry of the ready product, which resources went in); whether a sale that the stock of
   resources cannot cover is refused, as a short deduction is today.
   Rechecks (point 9): how often at most (per day, per week), where the question appears (inside the app when it
   is open, or a notification, which a web app can only send after the user allows it), and whether the user can
   switch it off per item, per place or altogether.
   Item pictures (point 10): the user's own photo, a product picture found by barcode, or both; whether the
   picture belongs to the list item or to the inventory item behind it (then it follows the item everywhere);
   size limits and where files are kept; whether the offline checklist keeps pictures on the device. A product
   database's pictures come with licence terms that have not been examined.
   Several shots of one cart (point 11): what the earlier shots found has to go along with the next one, so an
   item seen twice is counted once and a second bottle next to the first is still counted; whether the trip is
   kept on the device or on the server. Time is the device's clock at the shot, not
   the date inside the photo file (the app downscales photos, and a gallery photo may be old). Place needs the
   user's permission and HTTPS; the store already chosen for a list (CM-083) stands in when it is refused. Keep
   "which store", not coordinates: where somebody shops is personal data. Time and place say which shots belong
   together, not what changed between them. Today each photo is answered alone and nothing is
   kept between photos (D14). First run on 2026-12-25, one cart shot twice: Sonnet 5.6 and Opus 5.6 gave the
   same five products both times; Haiku 5.5 missed a half-hidden bottle and counted the eggs differently in the
   two shots, so repeated shots cannot simply be added up.
2. **Sharing without an account.** Does a list link or QR code (D20, CM-088..090) still let someone in, or does
   the code become an invitation to join the party after signing in? CM-088 is the next unticked client task.
3. **Parties.** Can one person belong to several (home and work)? Are there roles (who may adjust stock, who
   only looks), and does a business need them from the start?
4. **Sign-in service.** Build on a ready identity service instead of writing one. Candidates to compare, none
   chosen and none costed: Microsoft Entra External ID (the owner has Azure), Keycloak (open source,
   self-hosted), and the providers' own sign-in directly. Okta is usually what a business's staff sign in with,
   which is a different need from Google or Facebook for individuals.
5. **When.** Before or after the first public test. The phone and the planned tunnel serve today's build with no
   accounts; a shared public service should not open before sign-in exists.
6. **Data.** Keep SQLite, with one file for all parties or one per party, or move to a server database. A
   separate installation for a big brand works either way.
7. **Existing decisions.** Confirm that Q-08 ("one deployment per brand, no shared instances, no accounts") is
   withdrawn in favour of answer 4 above.

## Tasks this could change

- Open and affected: CM-088, CM-089, CM-090 (QR sharing by secret link), CM-053 and CM-052 (hosting shape and
  cutover), INV-061 (production deploy).
- Done and affected if approved: CM-040 (address and key in settings), CM-070..073 (white label terms),
  INV intake from one configured list.
- Not affected: CM-087 and REC-007 (recognition).

No task is added, removed or re-ordered by this document.

## Future idea: self-checkout with supermarkets (owner 2027-01-02)

Owner: "self checkout integration with supermarkets(scan all products and pay straight away). Future ideas". Recorded, not scheduled; no task exists. What follows is the lead's first thinking, nothing of it was researched. (Later the same day: prices of everyday goods are published daily, see published-prices.md; that helps step 1.)

- **The idea:** scan each product while it goes into the cart, pay in the app, leave without a queue.
- **What exists already:** barcode scanning, lists, stores with aisles, spending from receipts, stock that fills itself.
- **What only a shop can give:** its prices and offers, goods sold by weight, age checks, checks against theft, the payment and the fiscal receipt. So it needs an agreement with a chain and a way into its till system; the app cannot do it alone.
- **Possible steps, each of use by itself:**
  1. Without a partner: scan while shopping, tick the list, show a running total from prices on earlier receipts, marked as an estimate. Payment stays at the till.
  2. One small independent shop, perhaps one that uses the business portal: its own prices, the cart handed to its till as a QR code. The shop's till takes the money and prints the receipt.
  3. A chain: payment in the app through the chain's system or a payment provider.
- **To find out before step 2:** the rules for fiscal receipts when paying in an app (Bulgaria first), which till systems small shops use and whether they take a cart from outside, whether chains offer any access, who is liable for a wrong price. PLAN D35 (the portal is not a cash register) stands until the owner decides otherwise.
