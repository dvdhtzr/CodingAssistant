# Archive

History, not instructions. Nothing in this directory is part of the running application, and
nothing here is maintained. It is kept because milestone records refer to it as evidence.

- Archived files keep their original bytes, so hashes recorded in milestone evidence still match.
- Do not run archived scripts. Do not treat an archived document as the current plan, status or rule.
- To reproduce a historical result, check out the commit named in its record. The scripts and the
  source they checked are both there, in the layout they expect.

## `scripts/`

The owner-host scripts from finished campaigns (Agent Observatory AO1 to AO5, Agent Knowledge AK1 to
AK3, V7, V8, V9 and AET-11), including the two that generated the AO2 migrations. They moved here from the
repository root.

None of them validates the current application. All but `Test-Ao1Live.ps1` locate the repository as
the parent of their own directory, which was correct only while they lived in the former `v2/`
directory. Most also require an exact historical commit and branch.

To validate the current application, use `Test-CodingAssistant.ps1` at the repository root.
