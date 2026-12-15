# CRM billing readiness

Billing data lives in its own tables (`BillingProfile`, `BillingDocument`, `BillingScheduleItem`), keyed by `PotentialId` with no foreign key, so billing can be moved out of CRM later.

- Outcome `Billable` follows Closed Won (`CrmStageRules.IsWonLike`). Migration `AddBillableStageAndMoveClosedWon` only creates the stage. Existing Closed Won potentials stay in Closed Won (none has billing details, so none is ready) and move to Billable once ready.
- Readiness (`BillingReadinessRules`): agreement document, purchase order document, PO number, billable contact name and email, invoicing method.
- Moving a potential into a Billable stage (stage move, bulk, update) returns 409 until ready. The schedule endpoint returns 409 until ready.
- Manager override: a CRM Manager can set `ReadinessOverride` (with a reason) so a potential counts as ready. Setting one needs the global Admin switch `CrmBillingOverrideEnabled` (App Settings, CRM; default off; `CrmBillingOverrideRules`), else 409. Removing an override is allowed unless it would leave a Billable potential not ready; existing overrides stay in effect when the switch is turned off.
- A potential in a Billable stage must stay ready: deleting the last agreement or PO document, clearing a required detail, or removing the override returns 409 (`BillingReadinessRules.BillableLockMessage`). The schedule is not a readiness condition and stays editable.
- Billable contact: picked from the potential account's contacts that have the Billing role (`ContactType` Billing) and an email. A name and email that match no account contact are created as a Contact with `ContactType` Billing and an optional relationship type when the details are saved (needs Organizations Editor; if refused the billing details still save). The inputs carry autofill-off attributes for browsers and password managers.
- Billable contact phone (`BillableContactPhone`) is saved with the details, filled in when a contact is picked, and copied to the new contact when one is created.
- Roles: CRM roles through `AuthGates.RequireBillingAccess` / `RequireBillingRead`, one place to swap for a Billing scope later. Document delete needs Manager.
- Documents go to the CRM Drive folder. Deleting a potential returns 409 while a billing profile exists.
- Invoicing methods: pick list in CRM Settings (`crminvoicingmethods`).
