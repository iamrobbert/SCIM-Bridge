# Importing users into Entra

The bridge can also work in the other direction: read users from the target, for example an HR system, and send them to Entra. This uses Entra's [API-driven inbound provisioning](https://learn.microsoft.com/en-us/entra/identity/app-provisioning/inbound-provisioning-api-concepts). Entra does not start this itself, so the bridge runs it on a schedule.

```
HR system ──▶ IUserImporter ──▶ import runner ──SCIM bulk, 50 users per request──▶ Entra: API-driven provisioning app
              (connector)       (core, cron)
```

A connector supports it by implementing `IUserImporter`; see [writing-a-connector.md](writing-a-connector.md#import-users-into-entra-optional).

## What a run does

1. The connector returns users. It decides whether that is everyone or only the users that changed.
2. The core skips users without an id and users it already saw in the run, and sends the rest in requests of 50.
3. Entra matches each user on `externalId`, which holds the target's own id, and creates, updates, enables or disables the account.

Users that are not in the import are left alone. A leaver has to be in it with `active` set to `false`. The API cannot delete users; use a Lifecycle Workflow in Entra for that.

A batch that Entra accepts is delivered, not yet applied. Whether each user was applied is in Entra's provisioning logs, 5 to 10 minutes later.

A manager who is new in the same import can be missing on an employee at first, even when the provisioning logs say it was set. In our test the next import that included the employee filled it in.

## Set up Entra

1. Enterprise applications → New application → create **API-driven provisioning to Microsoft Entra ID** (or the variant for on-premises Active Directory). Microsoft's steps: [configure the app](https://learn.microsoft.com/en-us/entra/identity/app-provisioning/inbound-provisioning-api-configure-app).
2. Set a **Notification Email**. Without it the job goes into quarantine as soon as it starts.
3. Check the attribute mapping. `externalId` matches `employeeId` by default. If the target has no login name, map both `userPrincipalName` and `mailNickname` to something else, because Entra skips every new user without them. For example, the expression `Join("", [externalId], "@", DefaultDomain())` for `userPrincipalName` and `externalId` for `mailNickname`. Save the mapping before the first import.
4. Copy the **Provisioning API Endpoint** (Overview → View technical information) into `Inbound__Endpoint`.
5. Give the bridge's identity the Microsoft Graph application permission `SynchronizationData-User.Upload` with admin consent: [grant access](https://learn.microsoft.com/en-us/entra/identity/app-provisioning/inbound-provisioning-api-grant-access).
6. Click **Start provisioning**.

The settings are in [configuration.md](configuration.md#import-into-entra).

## Try it first

With `Inbound__DryRun=true` the bridge reads and checks the users and logs the counts, but sends nothing. It then needs no endpoint and no credentials. Add the connector's own settings and run one import:

```bash
docker run --rm -e Inbound__DryRun=true --env-file <connector settings> <connector image> import
```

## Schedule it

There are two ways, with the same code behind them:

- **Inside the bridge:** set `Inbound__Schedule` and keep the container running. A run that comes due while the previous one is still going is skipped.
- **From the platform:** leave the schedule empty and start the image with the argument `import`. It runs once and exits with 0, or 1 if the import failed. Use this for a Kubernetes CronJob or a container job, and on platforms that scale to zero.

Every replica runs its own schedule. The result stays correct, but each replica uses the quota again, so set the schedule on one single-replica deployment only.

### How often

Entra allows 2,000 requests a day with Entra ID P1/P2 and 6,000 with Entra ID Governance. The most full imports that fit in a day:

| Users in the import | Requests per run | Runs per day, P1/P2 | Runs per day, Governance |
|---|---|---|---|
| 1,000 | 20 | 100 | 300 |
| 5,000 | 100 | 20 | 60 |
| 10,000 | 200 | 10 | 30 |
| 50,000 | 1,000 | 2 | 6 |

## When something fails

| What happens | What the bridge does |
|---|---|
| The connector fails halfway | Ends the run as failed. Users already sent stay sent. |
| `429` | Waits as long as Entra asks and tries again. If that is more than 10 minutes, the daily quota is probably used up, and the run ends. |
| `500` because Entra's queue is full | Waits 5 minutes and tries again. |
| Other `5xx`, or no connection | Tries again after 5, 10, 20 and 40 seconds, then ends the run. |
| `400` on a batch | Logs Entra's answer, continues with the next batch and marks the run as failed. |
| `401`, `403`, `404` | Ends the run. Check the permission, the credentials and the endpoint. |

Every log line of a run carries the same `CorrelationId`, and each batch is logged with Entra's request id. The logs name users only by their id in the target.

## Import and writeback in one connector

A connector that implements both `IUserImporter` and `IUserConnector` serves both directions from one image. In Entra that takes two apps: the API-driven one for the import and a normal SCIM app for the writeback ([connecting-entra.md](connecting-entra.md)).

- **One owner per field.** For example, HR owns name, department and status, and Entra owns the login name and work email. Do not send a field both ways.
- **Match on the HR id.** In the writeback app, map `employeeId` to `externalId` and match on that. The connector then returns its own id as `externalId`. This still has to be checked against a real tenant.
- **Never create or delete employees.** Turn off Create and Delete in the writeback app, and let the connector refuse them and ignore `active`.
