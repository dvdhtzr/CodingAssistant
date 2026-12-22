# Finished campaign tests

These files belong to the V8 qualification campaigns D4 to D12 and the actual-model candidate runs
around them. The campaigns are finished. The files are kept because milestone records refer to them
as evidence, and because their model-free tests still check the ledgers and readers used in that
evidence.

- The project is part of the solution, so it builds and its model-free tests run with every full
  validation. The owner-host tests report a skip unless their environment variables are set.
- Every file keeps the bytes it had when it was moved here from `CodingAssistant.Host.Tests`. That is
  why the class is still called `VerificationScopeTests` and the namespace is still
  `CodingAssistant.Host.Tests`.
- Do not add tests of current behavior here. They belong in `CodingAssistant.Host.Tests`.
- `TestHost.cs` and `Fixtures/` are compiled from `CodingAssistant.Host.Tests`, so a change there also
  has to build here.

The scripts that ran these campaigns are in [`archive/scripts`](../../archive/README.md).
