# Local seed dataset

DL-126 (P0-014, Blueprint §12). Status: built and tested; not approved. **Local development only, synthetic data only.**

The seed tool (`backend/src/Tools/IAM.Tools.LocalSeed`) fills a local database with the blueprint's small, fixed dataset, so the portal, the workers and the [pilot](PILOT_END_TO_END.md) can be tried without typing it all in. It makes every change through the modules' own administration services as two people, a maker and a different checker, so permissions, maker-checker and audit all apply as they would through the portal. It writes no SQL and grants no permissions.

## What it creates
| Item | Count | Detail |
|---|---|---|
| Attributes | 3 | `company_code`, `department_code`, `ee_subgroup_code`: Code type, about the person, from HR source `local_seed`, Internal |
| Escalation workgroup | 1 | `iam_ops`, with the maker as its member; every seed entitlement escalates to it (CLAUDE.md rule 5) |
| Applications | 4 | `seed_directory`, `seed_finance`, `seed_hr_portal`, `seed_crm`; owner `--owner` |
| Entitlements | 20 | 5 per application; 4 standard (Medium risk, Primary accounts) and 1 privileged (High risk, Secondary accounts) each; owner `--owner`, who accepts each one |
| SoD rules | 2 | `dir_readers` with `fin_ap_approver`; `fin_ap_clerk` with `fin_ap_approver` |
| Naming rule | 1 | `seed_directory` Primary accounts: `seed.<company>.<department>.<subgroup>` (DL-129) |
| Birthright policy | 1 | `seed_joiner_directory`: joiners in department `010` get `dir_readers`, with no per-person approval |
| Approval matrix | 1 | three rules (below); only if the deployment has no matrix yet |
| People | 100 | written to `hr-joiners.json`; the Lifecycle worker records them through the real HR sync |

The people's codes keep their leading zeros: companies `0010` to `0050`, departments `010` to `100`, subgroups `01`, `02`, `05`, `07`, `10`, employee ids `000001` to `000100`. Companies repeat every 5 people, departments every 10 and subgroups every 25.

**The approval matrix, and its conflicting rules.** The three rules overlap on purpose, the blueprint's "conflicting approval policies":

| Priority | Matches | Route |
|---|---|---|
| 300 | the person's `department_code` is `010` | entitlement owner |
| 200 | the entitlement is privileged | entitlement owner, then application owner |
| 100 | the person's `company_code` is `0010` | application owner |

Everyone in department `010` is also in company `0010`, so a request from them can match all three rules. The highest priority wins. Rules with the same priority that might both match are refused when proposed (DL-090e). There is no catch-all rule: a request that matches nothing is held, never granted (CLAUDE.md rule 3).

**The simplest way is the one-command setup** (`scripts/local-up.sh`, [LOCAL_ENVIRONMENT.md](LOCAL_ENVIRONMENT.md), DL-127): it sets up the database, the access bootstrap and the roles below, then runs this seed with `dev.author`, `dev.checker` and `dev.requester`. The rest of this page is for running the seed on its own.

## Before you run it
1. Start the local database and apply the migrations ([LOCAL_ENVIRONMENT.md](LOCAL_ENVIRONMENT.md)).
2. Bootstrap access control ([ACCESS_CONTROL_BOOTSTRAP.md](ACCESS_CONTROL_BOOTSTRAP.md)). Then, with the usual two-person role change, assign:
   - to the maker (for example `dev.author`): **Policy author** and **Application administrator**;
   - to the checker (for example `dev.checker`): **Policy checker** and **Application checker**.

   Nobody may give themselves a role, so the maker and checker can't be the IAM Administrator who proposes these changes or the IAM Manager who approves them. The owner (for example `dev.requester`) needs no role. The checker must be neither the maker nor the owner.

   Pass each person by the subject id the API sees (the token's `sub`), not the username. The dev users' ids are fixed in `infra/docker/keycloak/import/iam-dev-realm.json`: `dev.author` is `0193f1c0-de70-7000-8000-00000000d004`, `dev.checker` `...d005` and `dev.requester` `...d001`.
3. Set the same settings the API uses, in the API's user secrets (the tool reads the same store) or as environment variables:
   - `IAM_DB_PROVIDER`;
   - `ConnectionStrings:identity`, `organization`, `catalog`, `policy`, `configuration` and `audit`;
   - the audit key settings.

   Every connection string must name `localhost`, `127.0.0.1`, `::1`, `(local)` or `.`.

## Run it

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
```

```powershell
dotnet run --project backend/src/Tools/IAM.Tools.LocalSeed -- --maker 0193f1c0-de70-7000-8000-00000000d004 --checker 0193f1c0-de70-7000-8000-00000000d005 --owner 0193f1c0-de70-7000-8000-00000000d001 --out C:\iam-seed
```

`--out` must be an existing absolute folder. The tool prints one line per item (`created` or `exists`) and writes:

| File | Use |
|---|---|
| `hr-joiners.json` | the 100 joiners; written once and kept on later runs |
| `lifecycle-worker.seed.json` | `Lifecycle:MockHr:Source` and `Path` for the Lifecycle worker |
| `provisioning-worker.seed.json` | binds `seed_directory` to the mock AD connector (never production-ready, CLAUDE.md rule 10), and lists what the mock holds (DL-129): base DN `DC=corp,DC=test`, the OUs `Users` and `Groups`, and one group per `seed_directory` entitlement. Flat keys, as user secrets store them |

Then start the Lifecycle worker with those settings (copy them into its user secrets, and the Provisioning worker's likewise; the one-command setup does both).

**The mock directory** (DL-129). The Provisioning worker's mock AD connector lives in memory. At start it holds exactly the OUs and groups listed in its settings, checked first: a name outside the base DN, a group outside a listed OU, a repeat, or a `mock-ad` binding to an unlisted OU stops the worker. It forgets every account it made when the worker stops, while the Account module still lists them, so later changes to those accounts fail (R-053). To start clean, recreate the local database.

**The naming rule** (DL-129). The seed makes the `seed_directory` Primary naming rule `seed.<company>.<department>.<subgroup>` (for example `seed.0010.010.01`), drafted and proposed by the maker and approved by the checker. The seed's codes give only 50 different names for 100 people: the second person with a name gets nothing (the directory refuses the create as `AlreadyExists`), never the first person's account. It records the people, and joiners in department `010` get their birthright plan. To walk the pilot, follow [PILOT_END_TO_END.md](PILOT_END_TO_END.md) from "Proposing and checking a link".

## Running it again
A second run finds everything and changes nothing.
- An item that exists and is active is kept as it is.
- An item with a seed key that exists but isn't finished (a draft, or a proposal waiting) stops the run, naming it. Finish or withdraw it in the portal, then run again. The seed never approves something it didn't propose in the same run.
- The matrix is never replaced. If the deployment already has a published matrix, the seed reports it and leaves it alone.
- The HR file is kept, because an HR event id must never be resent with other content.

To start over, recreate the local database ([LOCAL_ENVIRONMENT.md](LOCAL_ENVIRONMENT.md)) and delete the `--out` folder.

## When it refuses
| Message | Fix |
|---|---|
| `runs only with DOTNET_ENVIRONMENT=Development` | Set it. The tool never runs in any other environment. |
| `names a database host that isn't this machine` | Point the connection string at the local database. A name that only resolves to this machine is refused too. |
| `must be sign-in ids` / `the checker must be a different person` | Use three sign-in ids; the checker can't be the maker or the owner. |
| `--out must be an existing absolute local directory` | Create the folder; network paths are refused. |
| `ConnectionStrings:<schema> is not set` | Add it, as for the API. |
| `Stopped: <item>: refused (…NotAllowed)` | The maker or checker lacks a role from step 2. |
| `Stopped: <item> exists but isn't …` | See "Running it again". |

## Security notes
- The tool acts as whichever sign-in ids it is given, without a sign-in. That is why it refuses anything that isn't Development with a local database. It must never be packaged into an image or run against a shared environment. The audit trail records the given ids as the actors.
- All data is synthetic. Don't replace it with real people's data: the HR file is the HR authority for its source.
- The attributes' freshness is set to one year so local values don't go stale between runs. That is a local convenience, not a recommendation for real attributes.
- The `iam_ops` workgroup has the maker as its only member, so escalations go to them. Change its members in the portal (with a second person) if you test escalation with others.
