# Tyme: WorkingHours import, team report loading, dashboard widgets

**Status:** Shipped.

## Import from WorkingHours

**Where:** Tyme → Import (`tyme/import-workinghours`, `ImportWorkingHours.razor`). Any Tyme user can import
**their own** entries. Parsing and planning rules live in `My.Shared/Rules/WorkingHoursImportRules.cs`
(unit-tested in `My.Tests/Rules/WorkingHoursImportRulesTests.cs`).

**Input:** a `.xlsx` or `.csv` export with the columns Day, Start, End, Work unit description, Duration, Task.
Times are read in the user's Tyme time zone.

**Flow**
1. Choose the file. It is read in the browser; nothing is saved yet.
2. Match each WorkingHours task to a Tyme project (or leave "No project").
3. Review every row. Statuses: Ready, Already in Tyme, Repeated in file, Too long, In a submitted month, Error.
   Only Ready rows are ticked by default. Submitted-month and error rows cannot be included. Too-long rows are
   capped at 23:59 when included.
4. Import. Rows are saved one at a time with progress; **Stop** ends early and keeps what is saved. Failures are
   listed with the reason.

**Checks that matter**
- Start and End must agree with Duration within `SpanToleranceHours` (0.26 h) or the row carries a warning.
- Task names are truncated to `WeekEntryGridRules.MaxTaskNameLength`.
- Duplicates are detected against existing entries and within the file.

## Team report loading

Tyme → Reports loads other people's time in pages instead of one large response
(`AnalyticsFunction` count and page endpoints, `TrackedTaskRangeQuery`). The page shows "Loading page N… x of y
rows" and a **Cancel** button; cancelling stops further page requests. A smaller date range or fewer employees
loads faster. The user's time zone is cached client-side (`UserSettingsService`) so it is not re-fetched per page.

## Dashboard widgets

The dashboard's **Manage Widgets** control shows, hides, and rearranges tiles (`DashboardLayoutRules`). A hidden
widget does not load its data. The CRM "Following" tile is one of them.

## Keyboard

`keyboard-page-nav.js` maps Left/Right arrows to: previous/next page on paged tables, previous/next week on the
Tasks week views, previous/next period on the Tyme calendar, and one stage column on the CRM Board. It does nothing
while typing or when a dialog, menu, or date picker is open.
