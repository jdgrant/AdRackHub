# Ad-Rack

Ad-Rack Services LLC distributes tourist brochures. Racks sit in hotels, attractions, highway exits, and rest areas. A customer pays Ad-Rack to keep that customer’s brochures in the racks on one or more routes.

Public site: [ad-rack.com](https://ad-rack.com). Terms: [ad-rack.com/terms](https://ad-rack.com/terms/).

Office:

- Ad-Rack Services LLC
- 7311 Hwy 329 #905
- Crestwood, KY 40014
- (502) 253-5454
- Billing email: billing@ad-rack.net

The internal app is **AdRackHub**, usually called the Hub. Production is [https://hub.ad-rack.net](https://hub.ad-rack.net). Local development is [http://localhost:5281](http://localhost:5281).

## What the Hub is for

The Hub is the operating system for the business. It holds the accounts, the routes and stops, the contracts, the brochure warehouse, driver visits, and the billing run that creates invoices in Wave.

Wave is the accounting system. The Hub decides who is billed, for which route, and on what schedule. Wave creates the invoice, takes payment, and is the source for paid / outstanding status that syncs back.

## Accounts

Every business record is a customer row. `type` says what kind:

| Type | Meaning |
| --- | --- |
| Customer | Paying account. Creating one, or promoting a prospect, assigns a brochure id and sends the account to Wave. |
| Prospect | A lead. Default for anything an agent creates unless the user says this business is already a customer. |
| Expanded prospect | A prospect tied to a target route. Agents cannot assign this type. |

Status is Active, Inactive, or Proposed.

Flags:

- **High value prospect** applies to prospects.
- **At risk** applies to customers.
- **Needs more info** is calculated. It is true when a street address or map coordinates are missing. Do not set it.

A contact’s `name` is the business name. `firstName` and `lastName` are the person. Roles are Primary, Billing, Operations, Marketing, and Other. A contact can be marked to receive invoices. LinkedIn values must be a profile URL (`linkedin.com/in/...` or `/pub/...`). Search URLs are rejected.

Invoice receipt is Mail, Email, or Both. A contact with `sendInvoice` and an email moves the account to Both.

There is an internal account named **Ad-rack**. Tasks that name no other account belong on that record.

## Routes, stops, and visits

A **route** is a named distribution run with a price and a billing frequency: Monthly, Quarterly, Every four months, or Annual. Products are **Exits** and **Rest areas**.

A **stop** is a physical rack location: Hotel, Attraction, Rest area, Other, or Prospect stop.

A **customer route** attaches an account to a route, either every stop or a chosen subset. Billing is per route assignment, not a single flat fee for the whole company.

Drivers log **stop visits** with the driver name and before and after photos. Those photos are operational records. They are not marketing assets.

Google Sheets is a source for route stop lists. The Hub can sync a route’s stops from a sheet.

## Brochures

Each paying customer gets a short **brochure id**. Printed labels and tote labels use that id.

Brochures live in a warehouse location: warehouse, rack, bin, and top or bottom shelf. Warehouse bins are not exposed on the agent API.

Scanned brochure PDFs arrive from Google Drive (`Scans/PDF/`). The batch pipeline turns them into PNG pages plus OCR, then into prospects with the scan attached. That pipeline is idempotent: an existing name is skipped, and a missing scan is still attached.

## Contracts and billing

A contract is the agreement to distribute on a route for a price and term. A contract can be a proposal. Contract PDFs and rate sheets are generated in the Hub.

Each month the Hub builds a billing run: which contracts are due, which invoices were already submitted, and which failed. Invoices go out through Wave. Customers receive them by mail, email (Mailgun, from billing@ad-rack.net), or both.

Billing statuses once Wave has an invoice number: Submitted, Received, Canceled.

The agent API can **read** bills due, outstanding invoices, the forecast, contract end dates, and the invoice-reminder template. It does not send invoices, mark them received, or edit contracts. Saving the reminder template is blocked unless an admin flag is turned on.

## Activities

Staff log work on an account: Note, Call, Email, Meeting, Action, Task, or Brochures Needed (the “911” kind). Status is New, Working, or Done. Open work is New and Working.

## Reports

Reports cover brochure inventory, inventory by route, contract history, profit and loss, contracts that have no inventory, rate sheets, hotel and rest-area customer lists, brochure and tote labels, and warehouse sheets.

## How people use it

Signed-in users see Dashboard, Customers, Prospects, LinkedIn, Billing (run, outstanding, forecast, end dates), Reports, Routes & Stops (routes, estimate, inventory, stops, maps, prospect stops, Google Sheets), and Admin (users, invoice reminder, agent API docs).

Roles are Dashboard, Customers, RoutesStops, and Admin. Admin includes the others.

## Rules that protect the business

- Search before creating an account. If the create call returns possible duplicates, stop and let a person choose. Do not invent a second record.
- New records are prospects unless the business is already paying.
- Promoting a prospect to a customer assigns a brochure id and creates the Wave customer. That is a real side effect.
- Nothing in the agent API deletes an account, contact, invoice, or contract.
- Do not send invoices, mark them paid, or change contract terms from an agent.
- Do not guess an account name. A task with no account is for **Ad-rack**.
- Brochure images, Wave tokens, and production settings stay on the server. A deploy must not replace them.
