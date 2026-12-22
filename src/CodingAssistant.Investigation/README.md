# Investigation (not part of the running application)

Causal defect investigation from V8 milestones D12.2 to D12.4: exact source evidence, causal
hypotheses, independent adjudication and a benchmark for reviewers. It grants no authority to infer,
repair or execute.

No application project references this one, and an architecture test keeps it that way. Only the
finished campaign tests in `tests/CodingAssistant.Campaigns.Tests` use it today.

It is kept because the approved AEI direction names these types as the starting point for AEI-1
(benchmark) and AEI-6 (causal diagnosis). See [AEI progress](../../docs/AEI_PROGRESS.md). When that
work begins, move what it needs into the application and delete the rest.

The files keep the namespaces they had in Domain, Application and CodeAtlas, so the campaign tests
that name them did not have to change.
