# Published supermarket prices (lead, 2027-01-02)

Owner: "Can we get prices from the official web sites of the supermarkets(if they have such)?" and "can we have an estimate of the list based on the published prices so that a person can compare them". Decision: PLAN D39.

## The source

- https://kolkostruva.bg/opendata (Commission for Consumer Protection, КЗП): one ZIP per day, `/opendata_files/YYYY-MM-DD.zip`, about the last two weeks. On 2027-01-02 at noon the newest was 2027-01-01.
- 2026-12-30: 20.6 MB, 179 MB unpacked, 60 CSV files (one per company, the name holds its registration number), 1,097,526 rows. UTF-8, comma. Columns: settlement code (EKATTE; Sofia 68134), shop, product name, product code, category number, retail price, promotion price (empty or 0 when none). Euro.
- Some files break the quoting of shop names, so a row can have a column too many (seen: СИБИЕС). Skip and count such rows, never guess.
- Duty to report: art. 68п of the Consumer Protection Act, until 2027-08-09 (https://kzp.bg/bg/kolkostruva/instructions). The source may end then.
- Use: the terms of kzp.bg allow free use with the source named (https://kzp.bg/bg/terms). They are written for the main site; to be confirmed for this data before the public address opens.
- Not used: the web sites of the chains themselves. Nobody looked at their terms; collecting from them breaks easily.

## What is in it (Sofia, 2026-12-30)

| Chain | Products | Same price in all its Sofia shops | Size in the name |
| --- | --- | --- | --- |
| Kaufland | 2361 | 98% | 92% |
| Fantastico (ФАНТАСТИКО ГРУП) | 2218 | 100% | 92% |
| CBA (Burlex file, whole country) | 1514 | 91% | 89% |
| Billa | 1414 | 81% | 84% |
| eBag (online) | 842 | 100% | 100% |
| Lidl | 804 | 99% | 13% |
| T Market | 564 | 100% | 83% |

- Real barcodes only in 2 of 60 files; the large chains use their own codes. Products of two chains can be compared only by category, name and size.
- The category number is the key: these seven chains use 85 categories, 80 of them in at least five of the seven. Searching by words alone fails: "банани" finds baby food, "домати" finds tins, "яйца" finds pasta. Within the category the word is right.
- Found at nearly every chain: bread, milk, yoghurt, cheese, butter, eggs, meat, rice, pasta, sugar, flour, oil, fruit and vegetables, coffee, water, toilet paper, shampoo.
- Not in the basket, so without a price: cola, chocolate spread, nappies (only wipes).
- Traps: Lidl rarely states the size; meat is given per kilo or per pack without saying which; loose goods for the counter stand beside packs (an 8 kg bucket of cheese); multipacks ("6бр х 1.5л", "4x80 бр"); sizes written "1л", "1 л.", "1000мл", "0,75л", "400г/240г".
