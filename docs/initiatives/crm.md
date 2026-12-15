# CRM (potentials)

**Status:** Shipped. Sections A to J and billing readiness are all in.  
**Code:** `My.Client/Pages/Crm/*`, `My.Client/Components/Crm/CrmDashboard.razor`, `My.AzureFunction/Functions/CrmFunction*.cs`, `My.DAL/Models/Potential*.cs`, `My.Shared/Rules/Crm*Rules.cs`.

## What it is

A pipeline of **potentials** (deals). Each potential has an account (an Organization), a contact, a stage, a probability, forecast revenue, forecast and actual close dates, plus a status list, a discussion, and stage-tagged attachments. Reports and a dashboard summarize the pipeline.

## Roles (scope `Crm`)

| Role | Can |
|---|---|
| `User:Crm` | Read, post discussion |
| `Editor:Crm` | Also create and edit potentials, statuses, attachments, contacts |
| `Manager:Crm` | Also archive and delete, manage stages, relationship types, discussion email recipients, change a potential's owner |
| `Analyst:Crm` | Read only (exact match, not on the ladder). May still follow/unfollow potentials — following is a personal notification preference, not a change to the potential |
| `UserAccess:Crm` | Grant CRM roles in the Users directory |

Global `Admin` does not pass CRM gates (use impersonation).

## Settings (CRM → Settings, Manager)

- **Stages:** name, default probability, outcome (Open, Closed Won, Billable, Closed Lost), order.
- **Relationship types:** what a contact is to us (Decision Maker, Influencer, Assessor).
- **Discussion emails:** which CRM users get an email when a discussion is posted. Nobody is emailed until a Manager picks recipients.
- **Lost reasons:** pick list shown when a potential is in a Closed Lost stage (see Section B).
- **Sources:** pick list for where a potential came from (see Section B).
- **Stale potentials:** days without activity before an open potential is stale (1 to 365, default 14). See Section F.
- Reminder emails are not here. A global Admin turns them on in Admin, App Settings, CRM (see Section E).

## Section A

- **Next action and due date** on every potential. A past-due date on an open potential shows red "overdue" in the list. Rule: `CrmNextActionRules`.
- **Owner:** set to the creator when a potential is created. Shown in the list and on the potential. Only a Manager can change it, and only to an active user with a CRM role. The list has a **My potentials** switch (`mine=true`).
- **Stale:** an open potential with no edit, status, discussion post or attachment for 14 days gets a **Stale** chip. The list has a **Stale only** switch (`stale=true`). The limit is a CRM Settings value (see Section F), default 14.

## Section B

- **Lost reason:** required when a potential is saved in a stage whose outcome is Closed Lost. It must come from the Lost reasons list. Moving a potential out of a lost stage clears the reason. Defaults: Price, Lost to competitor, No budget, No decision, Timing, Not a fit.
- **Source:** optional on every potential. It must come from the Sources list. Defaults: Referral, Existing customer, Website, Trade show, Cold outreach, Partner.
- **Settings:** both lists are edited in CRM → Settings (Manager). A name that a potential still uses cannot be removed or renamed. The lists are stored in `AppSettings` (`CrmLostReasons`, `CrmSources`) as JSON arrays. Rules: `CrmPickListRules`. Endpoints: `crmlostreasons`, `crmsources` (read for any signed-in user, save for Manager).

## Section C

- **Stage history:** each stage move on a potential is saved in `PotentialStageChanges` (from stage, to stage, when, who). Stage names are copied in, so history survives a rename or delete. A potential created in a stage has no move for its first stage. Moves are recorded from the update endpoint only.
- **Activity tab:** the potential page merges the creation, stage moves, statuses, discussion posts and attachments into one list, newest first. The merge is `CrmActivityRules`, done in the browser from the detail response (`StageChanges`, `Statuses`, `Discussions`, `Attachments`).
- **Dashboard numbers** (`CrmMetricsRules`, over non-archived potentials):
  - Open pipeline: open count and amounts added up. Weighted forecast: amount times probability.
  - Win rate: won divided by won plus lost. Shows a dash until something closes.
  - Days to close: average of creation date to actual close date, over won potentials that have a close date.
  - Overdue and stale counts use the same rules as the list.
  - Forecast by close month: open potentials grouped into Past due, the next six months, Later and No date. Past due, Later and No date appear only when used.

## Section D

- **Board:** `/crm/board` shows one column per stage, in stage order, with each non-archived potential as a card. A column header shows the count, the forecast revenue and the weighted amount (`CrmBoardRules.Totals`). The board has a search box and a My potentials switch. Nav has a Board link and the list page has a Board view button.
- **Drag to move:** an Editor or Manager drags a card to another column. Others see the board read-only. The move calls `POST crmpotentials/{id}/stage` (`MovePotentialStageDto`). The server sets the probability to the new stage default, saves the move in the stage history, and updates the actual close date (a closed stage keeps an existing date or takes today, an open stage clears it, `CrmStageRules.ResolveActualCloseOnMove`).
- **Lost stage:** a drop on a Closed Lost stage opens a dialog for the lost reason. Cancel leaves the card where it was. The server also refuses a move to a lost stage without a listed reason.
- **Limits:** the board loads up to the maximum list page size. Moving a potential out of a lost stage clears its lost reason.

## Section E

- **Daily reminder:** a timer (`SendCrmNextActionReminders`, 13:00 UTC) emails each potential owner one message listing their open potentials whose next action is due today or overdue. The email groups Overdue first, then Due today, with a link to each potential.
- **Who is included:** active, unarchived potentials in an Open stage with an owner, a due date on or before today, and an owner who is active and has an email address. Closed potentials are never listed (`CrmReminderRules.IsIncluded`).
- **Switch:** a global Admin turns it on in Admin, App Settings, CRM tab, Reminder emails. It is a deployment decision, so it is not a CRM Manager setting. The setting is `CrmReminderEmailsEnabled`. When missing it is off, so nothing is sent until an Admin opts in.
- **Sending:** `CrmReminderService` sends through `CrmDiscussionMailer` (Azure Communication Services). A failure for one owner is logged and does not stop the others. If ACS is not configured, nothing is sent.
- **Limits:** the email is plain text. The 13:00 UTC run date is the UTC date.

## Section F

- **List rows:** each potential is two lines. Line one is the name, Stale and Overdue chips, and the amount. Line two is account, contact, owner, stage, probability and forecast close. A third line shows the next action when there is one. A click or Enter opens the potential.
- **Sort by:** next action due (default), forecast close, amount, last activity, name, account, stage. Missing dates and amounts sort last. Ties sort by name.
- **Group by (list only):** none, account, owner, stage. Each group shows a count and a forecast total.
- **Filters:** stage, owner (including No owner), account, My potentials, Overdue, Stale only, and View Archived on the list. Stage, My potentials, Stale and Archived are asked of the server. Owner, account and Overdue narrow what the server returned (`CrmListViewRules.Filter`).
- **Board:** uses the same owner, account, Overdue, Stale, My potentials and Sort by choices. Sort by orders the cards inside each column.
- **Remembered choices:** the list and the board each keep the user's last choices in the browser (`LocalStorage`, keys `crm.list` and `crm.board`), the same way Tyme lists do. They are per browser, not per account. There is no default sort setting.
- **Stale days:** a CRM Manager sets it in CRM Settings, Stale potentials. Setting `CrmStaleDays`, API `GET`/`PUT crmstaledays` (read: any signed-in user, write: Manager). It drives the Stale chip, the Stale only filter, the dashboard Stale tile and its caption.
- **Limits:** owner and account choices come from the potentials the list returned. A saved owner or account with no potentials left is dropped so it cannot hide every row.

## Section G

- **List columns:** on a wide screen the list is aligned columns (Potential, Stage and owner, Next action, Forecast close, Amount) with two lines per row. The column headers sort the list (they set the same Sort by choice as the dropdown). Under 900px each row becomes a stacked card.
- **Next action quick edit:** an Editor can set, change or clear the next action from the row menu on the list or the edit icon on a board card, without opening the potential. `POST crmpotentials/{id}/next-action` (`SetNextActionDto`). Both fields blank clears it. It counts as activity.
- **Bulk update:** an Editor ticks rows on the list and chooses Move stage. A Manager can also change the owner. `POST crmpotentialsbulk` (`BulkUpdatePotentialsDto`, up to 200 potentials). A move into a Closed Lost stage asks for one lost reason for all of them. Each move is saved in the stage history. Archived potentials and ones already in that stage or with that owner are skipped and counted. The shared move is `CrmFunctions.ApplyStageMove`, also used by the board.
- **CSV export:** Export CSV downloads the potentials the list is showing now (after every filter and the sort). Columns include owner, stage, amount, dates, overdue, stale, source and lost reason (`CrmCsvRules`). A cell that starts with `=`, `+`, `-` or `@` gets a leading apostrophe so a spreadsheet does not run it as a formula. The file starts with a byte order mark so Excel reads UTF-8.
- **Reporting page (`/crm/report`):** a flat grid of potentials (no grouping), with its own Stage/Closing date/Search filters, a Columns picker (show/hide any column) and a Stage Row Highlight switch — both persisted per user in `localStorage` (`crm.report.prefs`). Its Export menu offers CSV (plain, built client-side like the list's), or Excel/PDF (`GET crmreportexport?format=xlsx|pdf`, capped at 10,000 rows): those two carry the stage color — as a row fill when Stage Row Highlight is on, or always in the Stage column's left border otherwise — since a CSV can't carry color. `CrmReportExportService` builds both from the same `CrmCsvRules.ReportHeaders`/`ReportCells` the CSV path uses, so all three formats always show the same columns; the generic part of the Excel build (`ExcelExportService`) takes plain headers/rows and is reusable by any future report that wants a colored Excel export.
- **Contact edit:** on a potential, an Editor can pick Edit contact beside the contact to change name, type, title, phone and email without leaving the page. `PUT crmcontacts` (`UpdateContactDto`). Type and relationship stay as they are when sent blank.
- **Stages checked against the spec:** the default stages are Lead 5, Qualified 10, Value Proposition 30, Proposal 50, Negotiation 70, Closed Won 100, Closed Lost 0. That covers the stages in the original spec (Qualification, Value Proposition, Proposal, Negotiation, Closed Won or Lost) and adds an early Lead stage. Probabilities are only defaults, and a Manager can rename, add, remove and reorder stages in CRM Settings, so no change was needed.

## Section H

- **Follow/subscribe, step 1 — settings foundation:** one global toggle, `CrmFollowSystemDefault` (are potentials followed by default), in Admin, App Settings, CRM tab. Anyone with a CRM role may follow — there is no separate eligibility gate; role assignment is the gate. Rules: `CrmFollowRules.EffectiveFollow` (per-item override → personal default → system default).
- **Personal preferences** (`/settings`, CRM tab, shown to any CRM-scoped user, always editable): `UserSettings.CrmFollowPersonalDefault` (null = inherit the system default) and `UserSettings.CrmNotifyOnFollowedActivity` (default on — email me about discussion posts on potentials I follow). Being tagged in a discussion (Section I) always emails the tagged user regardless of this setting — tagging and following are deliberately separate notification channels.
- **The old blanket "Discussion emails" list is retired.** It used to let a Manager pick users who got emailed on every discussion post on every potential, with no per-user or per-item control — redundant with Follow, which answers the same question per potential per user. `GetCrmUsers`/`CrmUsersAsync()` (route `crmusers`) replaces the old `crmnotifyusers` endpoint as the generic "every CRM-scoped user" list still used by the owner pickers (bulk update, potential detail) and the future @ mention picker.
- **Follow/subscribe, step 2 — per-item follow and notification.** `CrmFollow` (PotentialId+UserId, `IsFollowing`) holds only a row when a choice differs from the user's effective default; `SetCrmFollow` (`PUT crmpotentials/{id}/follow`) deletes the row again if the chosen value matches the default, keeping the table lean. The potential page has a Follow/Following button (any CRM reader, not just Editor+). Every `PotentialListItemDto` (list, board, detail) carries the requester's effective `IsFollowing`, filled by `FillIsFollowingAsync`. A "Following" switch sits next to "My potentials"/"Stale only" on the list and board (`?following=true`, same per-browser-remembered pattern).
- **Discussion-post notification is live.** Posting a discussion now emails every CRM-scoped user who effectively follows that potential and has not turned off `CrmNotifyOnFollowedActivity`, excluding the author (`NotifyFollowersAsync`, still through `CrmDiscussionMailer`). This replaces the retired blanket list end to end.
- **Follow/subscribe, step 3 — dashboard widget.** "CRM following" (`DashboardLayoutRules.CrmFollowing`) is a separate, optional tile next to the existing CRM summary tile, shown to the same `hasCrmAccess` users. `GetCrmFollowing` (`crmfollowing`) returns up to 10 non-archived followed potentials, soonest next-action-due first, via `CrmFollowingWidget.razor`. Section H is now complete.

## Section I — discussion tagging and threading (complete)

- **One level of replies.** `CrmDiscussion.ParentCrmDiscussionId` (nullable self-FK) — a reply's parent must itself be top-level; `CrmDiscussionThreadRules.CanReplyTo` rejects a reply-to-a-reply. The Discussion tab groups by `ParentCrmDiscussionId == null` for the top-level list, each followed by its replies (oldest first, indented).
- **Explicit @ mention, not text parsing.** The composer sends `MentionedUserIds` (picked from the same `CrmUsersAsync()` list the owner pickers use) — the server resolves them against `CrmUsersQuery()`, dropping the author and anyone without a CRM role. `CrmDiscussionMention` (CrmDiscussionId+UserId, `ViewedAt` nullable) records who was tagged on which comment.
- **Tagging always emails, independent of Follow.** `NotifyMentionedAsync` sends to every tagged user with an email address immediately on post, with no `CrmFollow`/`CrmNotifyOnFollowedActivity` gate at all — being tagged is its own channel, separate from `NotifyFollowersAsync` (both can fire on the same post; a tagged follower gets two distinct emails, which is correct — they're two different reasons to be told).
- **"Flag for review."** `CrmDiscussion.NeedsAttention` (bool), set by the author at post time, shown as a chip on the comment.
- **Per-mention read tracking.** `PUT crmpotentials/{id}/discussions/mentions/viewed` marks every one of the caller's unviewed mentions on that potential as viewed; the client fires it once whenever the Discussion tab's data loads (viewing the page counts as "opening" the mention).

## Section J — manager feedback batch

- **Per-stage stale days.** `CrmStage.StaleDaysOverride` (nullable int) overrides the module-wide "Stale potentials" default from Settings for that one stage. `CrmStaleRules.EffectiveStaleDays(stageOverride, moduleDefault)` resolves override-or-default everywhere stale is checked (list, board, dashboard, CSV, reminders). Settings has a numeric field per stage row, blank meaning "use the default."
- **Per-stage color.** `CrmStage.ColorHex` (nullable), picked from a fixed 5-swatch palette (Red/Orange/Yellow/Blue/Green — `CrmStageColorRules`), not a free color wheel; more than one stage may share a color. `CrmStageColorRules.Resolve` falls back to neutral gray when unset. Shown as the top border accent on Board columns and the Dashboard stage tiles, and (on the Report page) as the Stage column's left border, or a full-row tint when Stage Row Highlight is on. Column-header *text* is never colored by the raw stage hex — only the accent border is — since a saturated color (e.g. yellow) as body text on white is close to unreadable.
- **Report page search/filter feedback.** The Reporting page search box (and Stage/date filters, same `ReloadAsync`) shows a small spinner next to the field while the server request is in flight, so pressing Enter or changing a filter has a visible result instead of a silent request.
- **Report Columns-picker layout.** The up/down reorder arrows in the Columns menu sit at the right edge of each row (checkbox left, arrows right), not crowded next to the checkbox.
- **Board tab is first** in the CRM nav (before List, Reporting, Settings) — it's the page managers open most.
- **`UserAccess:Crm` role visibility.** The role was always assignable; it just sorted to the very end of every scope/role list in the user-role picker because `RolePicker.razor`'s `ScopeOrder`/`RoleRank` arrays never listed `Crm`/`Analyst`. Both arrays now include them, so CRM roles (including `Analyst`, the orthogonal read-only one) sort alongside every other module instead of trailing off-screen.
- **Inline `@mention` autocomplete** on discussion comments, replacing the separate "Tag someone" multi-select below the textarea. Typing `@` plus letters narrows a floating list of CRM-scoped users (`CrmMentionRules.FilterUsers`, prefix match on name) via a small JS interop helper; picking one inserts `@FullName` and adds that user to the same `MentionedUserIds` the old picker fed, so posting and mention notifications (Section I) are unchanged.
- **Probability / Forecast Revenue / Expected Revenue are three independent, always-editable fields**, not one computed from the others. `Potential.ExpectedRevenue` is its own stored column; `Potential.ExpectedRevenueIsManual` flips true the moment someone types directly into that field. A module-wide "Auto-calculate Expected Revenue" toggle (Settings, Manager-only; `GetCrmAutoCalculate`/`SaveCrmAutoCalculate`, `Constants.SettingKeys.CrmAutoCalculateExpectedRevenue`) controls whether the field keeps recomputing from Amount × Probability — `CrmExpectedRevenueRules.ShouldAutoCalculate(toggleOn, isManual)` is the single precedence rule client and dashboard rollups agree on. A manual override can be reset back to auto-calculate from a button next to the field. Dashboard/report totals now sum the stored `ExpectedRevenue` column instead of recomputing it, so a manual override shows up in rollups too.
- **Multi-file attachments.** The potential Attachments tab uses `FileDropZone` (styled drag/drop, the same component Intranet uses) instead of a bare native `<InputFile>`, with a new `Multiple` parameter so more than one file can be picked or dropped at once; each file still goes through `CrmAttachmentRules.TryValidate` individually.

## Account can be a department

- `Potential.DepartmentId` (nullable, no foreign key, like `ContactId`) points at a department of the potential's organization. `ResolveLinksAsync` rejects a department from another organization and drops it when there is no organization.
- `AccountNameRules.Compose` builds "Sample Org - Planning". The list, board, report and CSV show `AccountName`; the potential page keeps `OrganizationName` plain because the organization picker searches by it.
- The Account filter and the owner/account pickers stay at the organization level, so picking Sample Org includes every department.
- Deleting a department or an organization clears the link (`CrmReferenceCleanup`). A change of department alone is reported in the change email under "Organization".

## Review fixes

- **Whole list:** the list and the board read every page of `crmpotentials` (`CrmService.ListAllAsync`), so owner, account and Overdue filters, sort, column totals and CSV export cover every potential, not the first 50. The server orders by forecast close, name, then id so pages do not overlap. A set that still has not ended after 200 pages (10,000 rows) fails the load with its own message, since narrowing the filter is what helps there, not retrying.
- **Search:** the list and board search boxes search as you type, 300 ms after the last key.
- **Bulk selection:** a row that a filter hides is dropped from the selection, so Apply only changes rows on screen.
- **Actual close:** an open stage never has an actual close date. Saving the form on an open stage clears it, and the date picker is off until the stage is closed (`CrmStageRules.ResolveActualClose`).
- **Archived:** `PUT crmpotentials` refuses an archived potential, like move, next action and bulk. The potential page is read-only until a Manager restores it.
- **Contact edit:** `PUT crmcontacts` needs Editor on Organizations — a CRM Editor can link any contact to a potential they can edit, so "a potential uses it" was never a real barrier. The Edit contact button on the potential page only shows for someone who also has that role.
- **Stage outcome:** a Manager cannot change a stage's outcome while potentials are in it (409). Move them first.
- **Dashboard day:** the dashboard sends the browser's date (`?today=yyyy-MM-dd`, within one day of UTC) so Overdue matches the list. The Stale tile is a SQL count using the same filter as the list (`CrmPotentialQueries.IsStale`), and the page no longer runs three subqueries per potential.
- **Reminders:** the reminder query selects open-stage potentials only.
- **Switches (Stale only, My potentials, Archived):** each switch reloads the list or board. Only the newest load shows its rows, so quick toggles cannot show an older answer. A failed load shows an error and keeps the rows on screen instead of an empty list. The Owner and Account filters keep the picked choice when a switch narrows the result (`CrmListViewRules.BuildChoices`). An empty list under a filter says "No potentials match the filters."

## Design decisions

- Scope `Crm` (`User` / `Editor` / `Manager` / `UserAccess`, plus the read-only `Analyst`). Nobody is seeded with CRM roles; an admin assigns them. Nav and API stay hidden (403) until a CRM role is present.
- Potentials are **not** Tyme projects. A won potential does not become a project.
- `ContactId` and `DepartmentId` on a potential are stored without a foreign key. Delete paths clear the links through `CrmReferenceCleanup` before a contact, department or organization is deleted.
- Potential descriptions are capped at 500 characters (`CrmValidators.DescriptionMaxLength`).
