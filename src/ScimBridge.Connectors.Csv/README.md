# CSV connector

Imports users from one CSV file into Entra, for example an HR export on a file share. On every run it reads the whole file again, changed or not. Entra finds nothing to update for users that stayed the same.

It only imports: it serves no SCIM endpoints and never writes to, moves or remembers the file. How the import itself works, and what to set up in Entra, is in [docs/inbound-provisioning.md](../../docs/inbound-provisioning.md).

## Settings

| Variable | Default | |
|---|---|---|
| `Csv__Path` | | Required. The file to import, for example `/data/users.csv`. Mount the share into the container; read-only is enough. |
| `Csv__Delimiter` | `,` | Use `;` for exports from an Excel with Dutch regional settings. |

## The file

- UTF-8 with a header row. A file in another encoding fails the run, so names never arrive mangled.
- Column names are not case-sensitive, and their order does not matter. Extra columns are ignored.
- Put quotes around values that contain the delimiter.
- Every row is a complete user, also when the file holds only the users that changed.
- Leavers stay in the file with `active` set to `false`. Users that are not in the file are left alone.

If the file holds only changes, it must stay in place until a run has read it. Run the import more often than the export, or export everyone.

A file that is read while it is being written can end in a cut-off value. The next run corrects that, but it is better to write to another name and rename the file when it is done.

## Columns

| Column | Required | SCIM attribute | Notes |
|---|---|---|---|
| `employeeId` | Yes | `externalId` | Entra matches on it, by default against `employeeId`. A row without it is skipped. |
| `active` | Yes | `active` | `true` or `false`. A row with anything else is skipped, so a bad export enables or disables nobody. |
| `givenName` | Yes | `name.givenName` | |
| `familyName` | Yes | `name.familyName` | |
| `displayName` | No | `displayName` | Built from the two names when empty. |
| `title` | No | `title` | |
| `department` | No | `urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department` | |
| `managerId` | No | `urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:manager` | The manager's `employeeId`. |
| `workEmail` | No | `emails[type eq "work"].value` | |
| `workPhone` | No | `phoneNumbers[type eq "work"].value` | |
| `hireDate` | No | `urn:ietf:params:scim:schemas:extension:scimbridge:1.0:User:hireDate` | `2026-12-31` or `2026-12-31T17:00:00+01:00`. A date without a time zone is UTC. Add the attribute in Entra and map it to `employeeHireDate`. |
| `leaveDate` | No | `urn:ietf:params:scim:schemas:extension:scimbridge:1.0:User:leaveDate` | As above, for `employeeLeaveDateTime`. |

A missing required column, or a missing file, fails the run. A skipped row is logged with its row number (the first row after the header is 1).

The column names are fixed for now. They are meant to become configurable, because not every HR export can be changed; they live in `CsvColumns.cs` for that reason.
