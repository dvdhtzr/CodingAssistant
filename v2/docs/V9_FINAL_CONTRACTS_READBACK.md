# V9.7 final contract prerequisite — independent evidence readback

Disposition: **V9_FINAL_CONTRACTS_READBACK_PASS** for development sequencing only (2026-12-12).

- Owner-tested/resumed runner commit: `4ffdbe6f71f658e7bdb0fb759169896b5dbbc0c1`.
- Original Host-test commit: `c7c8af276ed20c2937f31046c6cd4a3ed67a62c8`. GitHub compare confirms the only changed path between these commits is the acceptance runner.
- ZIP SHA-256: `5ceacfe4875278e8b553998405226e62d2c77a7bf3f0ea3174af3fd4a764f3b0`; archive CRC and exact unique entry inventory verified.
- Manifest SHA-256: `6eaf4a61b61d376ac451eceb0975950271038e875d5e7daf131569db76c26903`. All 41 declared artifacts match SHA-256 and byte length; all 13 stages exit zero, all 26 stdout/stderr hashes independently verified.
- Retained failed manifest SHA-256: `0859b8e1259798634fc6c8ad72fbb3217fa67c9a893781c3d8b6d11aaee611f8`. Retained three stages exactly match final manifest and original raw logs; failure was summary parser expecting 'passed' rather than 'succeeded'. No Host tests repeated.
- Raw detailed logs: 1/1 authenticated schema test, 11/11 Host regression cases, 4/4 generator tests, zero failures/skips; strict TypeScript stage passed. Five generated contracts plus inventory independently compared byte-identical between first and repeat.
- Core schema SHA-256 `eaa0a5df3fc702bd7d6ed5b0c60da5e2d7befdeaf27d5263f0cac98ea079eed3`; opt-in `f5bcab19a2292af6769316a5481f0a0a56ac9b1302b6d19c3d1d77b63011aada`. Both match resume hashes. Original failed manifest did NOT hash schemas before failure, so not independently time-bound to original capture. Fresh final capture remains mandatory.
- Both schemas expose V9HistoricalRecheck (project/cycle/recheck), V9StagedSuccessorPreview (project/cycle), V9RepairRecovery (project/proposal and latest child/source). Inspecting actual schemas confirms required path params and typed responses.
- Four unchanged generated contract Git blobs match committed tree exactly. New engineering artifact SHA-256 `1485f1f1663a9f66183da9c44d1233e5c203681dd763ef143f5e99df1207c0eb`, 62,701 bytes, Git blob `7fe8ad079a13285f65235e77345ac7f12106f6d5`; retained byte-exact in `7c69132e681d4f5048abf02e862847043d0a990d`. No hand-authored type drift.

## Following implementation

Frontend recovery wiring committed through `dd99833975ace85ff0eb3f60d7cdbb7f64f03c7c`: cycle-specific latest recheck then exact by-ID lookup with returned identity check; staged successor read-only preview and exact evidence-bound owner checkbox with fresh preview before admission, readback and no automatic retry; alternate strategy option tied to unique current ordinary lineage root, Host ChangeStrategy decision, exact child/source and independent current Lead proposal, fresh recovery/proposal readback before admission. Existing ordinary operations and Host admission safeguards unchanged. These frontend changes have not been compiled or browser-tested; targeted regression coverage and complete V9.7 acceptance still required.

No real local-model inference, production/generated-source execution or protected capture requested or evidenced. No V9 formal acceptance, merge, V1 replacement, or downstream advancement. Continue remaining frontend parity (including manual owner runtime-profile selection), product/accessibility refinement, real Host/browser journey and consolidated AC01–16 evidence. No extra intermediate owner validation requested. Preserve original roadmap and all safeguards.
